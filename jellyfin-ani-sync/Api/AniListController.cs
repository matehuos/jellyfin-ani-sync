#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using jellyfin_ani_sync.Api.Anilist;
using jellyfin_ani_sync.Configuration;
using jellyfin_ani_sync.Extensions;
using jellyfin_ani_sync.Helpers;
using jellyfin_ani_sync.Interfaces;
using jellyfin_ani_sync.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace jellyfin_ani_sync.Api {
    /// <summary>
    /// Endpoints backing the AniList panel injected into the Jellyfin web client.
    /// All endpoints act on behalf of the logged-in Jellyfin user.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("AniSync/AniList")]
    public class AniListController : ControllerBase {
        public const string ClientScriptResource = "jellyfin_ani_sync.Configuration.AniListClient.js";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILoggerFactory _loggerFactory;
        private readonly IServerApplicationHost _serverApplicationHost;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly IApplicationPaths _applicationPaths;
        private readonly IMemoryCache _memoryCache;
        private readonly IAsyncDelayer _delayer;
        private readonly ILogger<AniListController> _logger;

        public AniListController(IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            IServerApplicationHost serverApplicationHost,
            IHttpContextAccessor httpContextAccessor,
            ILibraryManager libraryManager,
            IUserManager userManager,
            IApplicationPaths applicationPaths,
            IMemoryCache memoryCache) {
            _httpClientFactory = httpClientFactory;
            _loggerFactory = loggerFactory;
            _serverApplicationHost = serverApplicationHost;
            _httpContextAccessor = httpContextAccessor;
            _libraryManager = libraryManager;
            _userManager = userManager;
            _applicationPaths = applicationPaths;
            _memoryCache = memoryCache;
            _delayer = new Delayer();
            _logger = loggerFactory.CreateLogger<AniListController>();
        }

        #region helpers

        private static bool IsAdmin(User user) =>
            user.Permissions.Any(permission => permission is { Kind: PermissionKind.IsAdministrator, Value: true });

        private static UserConfig? GetUserConfig(Guid userId) =>
            Plugin.Instance?.PluginConfiguration.UserConfig?.FirstOrDefault(config => config.UserId == userId);

        private static bool IsAniListAuthenticated(UserConfig? userConfig) =>
            userConfig?.UserApiAuth?.Any(auth => auth.Name == ApiName.AniList && !string.IsNullOrEmpty(auth.AccessToken)) == true;

        private AniListRatingApi CreateApi(UserConfig? userConfig) =>
            new(_httpClientFactory, _loggerFactory, _serverApplicationHost, _httpContextAccessor, _memoryCache, _delayer, userConfig);

        private BaseItem? GetVisibleItem(Guid itemId, User user) {
            var item = _libraryManager.GetItemById(itemId);
            return item != null && item.IsVisible(user) ? item : null;
        }

        private static ContentResult Json(JsonNode node) => new() {
            Content = node.ToJsonString(),
            ContentType = "application/json",
            StatusCode = 200
        };

        private static string ItemType(BaseItem item) => item switch {
            Episode => "Episode",
            Season => "Season",
            Series => "Series",
            Movie => "Movie",
            _ => item.GetType().Name
        };

        #endregion

        /// <summary>
        /// Everything the web client needs to render the AniList panel for a Jellyfin item.
        /// </summary>
        [HttpGet("Item/{itemId}")]
        public async Task<ActionResult> GetItem([FromRoute] Guid itemId, [FromQuery] bool refresh = false) {
            var user = _userManager.GetUser(User, null);
            if (user == null) return Forbid();
            var item = GetVisibleItem(itemId, user);
            if (item == null) return NotFound();

            var target = AniListItemResolver.GetMappingTarget(item);
            var userConfig = GetUserConfig(user.Id);
            bool authenticated = IsAniListAuthenticated(userConfig);

            var result = new JsonObject {
                ["supported"] = target != null,
                ["authenticated"] = authenticated,
                ["isAdmin"] = IsAdmin(user),
                ["itemType"] = ItemType(item),
                ["linked"] = false
            };

            if (target == null || !authenticated) return Json(result);

            result["mappingTargetId"] = target.Id.ToString("N");
            result["mappingTargetName"] = target is Season season && season.Series != null ? $"{season.Series.Name} - {season.Name}" : target.Name;
            result["hasManualMapping"] = AniListItemResolver.HasDirectMapping(target);

            var api = CreateApi(userConfig);
            var resolver = new AniListItemResolver(_httpClientFactory, _loggerFactory, _applicationPaths, _memoryCache, api);
            var resolution = await resolver.Resolve(item, refresh);
            if (resolution == null) return Json(result);

            result["linked"] = true;
            result["source"] = resolution.Source;
            result["aniListId"] = resolution.AniListId;

            var data = await api.GetMediaWithEntry(resolution.AniListId);
            if (data?["Media"] == null) {
                result["error"] = "anilist_unreachable";
                return Json(result);
            }

            result["media"] = data["Media"]!.DeepClone();
            result["viewer"] = data["Viewer"]?.DeepClone();
            return Json(result);
        }

        /// <summary>
        /// An AniList anime with the user's list entry.
        /// </summary>
        [HttpGet("Media/{mediaId:int}")]
        public async Task<ActionResult> GetMedia([FromRoute] int mediaId) {
            var user = _userManager.GetUser(User, null);
            if (user == null) return Forbid();
            var userConfig = GetUserConfig(user.Id);
            if (!IsAniListAuthenticated(userConfig)) return BadRequest("AniList is not connected for this user");

            var data = await CreateApi(userConfig).GetMediaWithEntry(mediaId);
            if (data?["Media"] == null) return StatusCode(502, "Could not reach AniList");

            return Json(new JsonObject {
                ["authenticated"] = true,
                ["linked"] = true,
                ["aniListId"] = mediaId,
                ["media"] = data["Media"]!.DeepClone(),
                ["viewer"] = data["Viewer"]?.DeepClone()
            });
        }

        /// <summary>
        /// Create or update the user's list entry (status, score, progress, rewatches, notes, privacy, dates).
        /// </summary>
        [HttpPost("Entry")]
        public async Task<ActionResult> SaveEntry([FromBody] AniListRatingApi.EntryUpdate update) {
            var user = _userManager.GetUser(User, null);
            if (user == null) return Forbid();
            var userConfig = GetUserConfig(user.Id);
            if (!IsAniListAuthenticated(userConfig)) return BadRequest("AniList is not connected for this user");
            if (update.MediaId <= 0) return BadRequest("Invalid media ID");
            if (update.Status != null && !AniListRatingApi.ValidStatuses.Contains(update.Status)) return BadRequest("Invalid status");
            if (update.Score is < 0 or > 100) return BadRequest("Invalid score");
            if (update.Progress is < 0 || update.Repeat is < 0) return BadRequest("Invalid number");
            if (update.Notes is { Length: > 5000 }) return BadRequest("Notes too long");

            var data = await CreateApi(userConfig).SaveEntry(update);
            if (data?["SaveMediaListEntry"] == null) return StatusCode(502, "AniList rejected the update");

            _logger.LogInformation("(AniList) User {User} updated list entry for media {MediaId}", user.Username, update.MediaId);
            return Json(data["SaveMediaListEntry"]!.DeepClone());
        }

        /// <summary>
        /// Remove an entry from the user's list.
        /// </summary>
        [HttpDelete("Entry/{entryId:int}")]
        public async Task<ActionResult> DeleteEntry([FromRoute] int entryId) {
            var user = _userManager.GetUser(User, null);
            if (user == null) return Forbid();
            var userConfig = GetUserConfig(user.Id);
            if (!IsAniListAuthenticated(userConfig)) return BadRequest("AniList is not connected for this user");

            return await CreateApi(userConfig).DeleteEntry(entryId) ? Ok() : StatusCode(502, "AniList rejected the deletion");
        }

        /// <summary>
        /// Search AniList (used to fix the linked anime).
        /// </summary>
        [HttpGet("Search")]
        public async Task<ActionResult> Search([FromQuery] string query) {
            if (string.IsNullOrWhiteSpace(query)) return BadRequest("Empty query");
            var data = await CreateApi(null).Search(query.Trim());
            var media = data?["Page"]?["media"];
            return Json(media?.DeepClone() ?? new JsonArray());
        }

        public class MappingRequest {
            public Guid ItemId { get; set; }
            public int AniListId { get; set; }
            public string? Title { get; set; }
        }

        /// <summary>
        /// Manually link a Jellyfin series/season/movie to an AniList anime. Used by syncing as well.
        /// </summary>
        [HttpPost("Mapping")]
        public ActionResult SetMapping([FromBody] MappingRequest request) {
            var user = _userManager.GetUser(User, null);
            if (user == null || !IsAdmin(user)) return Forbid();
            var item = GetVisibleItem(request.ItemId, user);
            var target = item != null ? AniListItemResolver.GetMappingTarget(item) : null;
            if (target == null) return NotFound();
            if (request.AniListId <= 0) return BadRequest("Invalid AniList ID");

            var config = Plugin.Instance!.PluginConfiguration;
            var mappings = (config.AniListMappings ?? Array.Empty<AniListMapping>()).Where(m => m.ItemId != target.Id).ToList();
            mappings.Add(new AniListMapping { ItemId = target.Id, AniListId = request.AniListId, Title = request.Title ?? target.Name });
            config.AniListMappings = mappings.ToArray();
            Plugin.Instance.SaveConfiguration();
            AniListItemResolver.InvalidateCache();

            _logger.LogInformation("(AniList) {Name} ({Id}) manually linked to AniList {AniListId}", target.Name, target.Id, request.AniListId);
            return Ok();
        }

        /// <summary>
        /// Remove the manual link of an item, returning to automatic detection.
        /// </summary>
        [HttpDelete("Mapping/{itemId}")]
        public ActionResult DeleteMapping([FromRoute] Guid itemId) {
            var user = _userManager.GetUser(User, null);
            if (user == null || !IsAdmin(user)) return Forbid();
            var item = GetVisibleItem(itemId, user);
            var target = item != null ? AniListItemResolver.GetMappingTarget(item) : null;
            if (target == null) return NotFound();

            var config = Plugin.Instance!.PluginConfiguration;
            config.AniListMappings = (config.AniListMappings ?? Array.Empty<AniListMapping>()).Where(m => m.ItemId != target.Id).ToArray();
            Plugin.Instance.SaveConfiguration();
            AniListItemResolver.InvalidateCache();
            return Ok();
        }

        /// <summary>
        /// Pending "rate this anime" prompts for the current user (removed once returned).
        /// </summary>
        [HttpGet("Prompts")]
        public ActionResult GetPrompts() {
            var user = _userManager.GetUser(User, null);
            if (user == null) return Forbid();
            return Ok(RatingPromptQueue.Drain(user.Id));
        }

        /// <summary>
        /// The web client script. Loaded automatically via the File Transformation plugin, or manually via a JS injector.
        /// </summary>
        [AllowAnonymous]
        [HttpGet("ClientScript")]
        [Produces("application/javascript")]
        public ActionResult GetClientScript() {
            if (Plugin.Instance?.PluginConfiguration.enableAniListWebUi == false) {
                return Content("/* Ani-Sync AniList web UI disabled */", "application/javascript");
            }

            Stream? stream = GetType().Assembly.GetManifestResourceStream(ClientScriptResource);
            if (stream == null) return NotFound();
            Response.Headers.CacheControl = "no-cache";
            return File(stream, "application/javascript");
        }
    }
}
