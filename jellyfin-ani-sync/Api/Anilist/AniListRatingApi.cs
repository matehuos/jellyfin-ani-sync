#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using jellyfin_ani_sync.Configuration;
using jellyfin_ani_sync.Helpers;
using jellyfin_ani_sync.Interfaces;
using jellyfin_ani_sync.Models;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace jellyfin_ani_sync.Api.Anilist {
    /// <summary>
    /// AniList calls used by the in-Jellyfin rating / list editing UI.
    /// Results are returned as raw JSON nodes so they can be forwarded to the web client untouched.
    /// </summary>
    public class AniListRatingApi {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILoggerFactory _loggerFactory;
        private readonly IServerApplicationHost _serverApplicationHost;
        private readonly IHttpContextAccessor _httpContextAccessor;
        private readonly IMemoryCache _memoryCache;
        private readonly IAsyncDelayer _delayer;
        private readonly UserConfig? _userConfig;
        private readonly ILogger _logger;

        public static readonly string[] ValidStatuses = { "CURRENT", "PLANNING", "COMPLETED", "DROPPED", "PAUSED", "REPEATING" };

        private const string MediaFields = @"
            id
            siteUrl
            episodes
            format
            status
            season
            seasonYear
            averageScore
            meanScore
            isAdult
            title { userPreferred romaji english native }
            coverImage { large medium color }
            bannerImage
            nextAiringEpisode { episode airingAt }";

        private const string EntryFields = @"
            id
            status
            score
            progress
            repeat
            notes
            private
            startedAt { year month day }
            completedAt { year month day }";

        public AniListRatingApi(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory, IServerApplicationHost serverApplicationHost, IHttpContextAccessor httpContextAccessor, IMemoryCache memoryCache, IAsyncDelayer delayer, UserConfig? userConfig) {
            _httpClientFactory = httpClientFactory;
            _loggerFactory = loggerFactory;
            _serverApplicationHost = serverApplicationHost;
            _httpContextAccessor = httpContextAccessor;
            _memoryCache = memoryCache;
            _delayer = delayer;
            _userConfig = userConfig;
            _logger = loggerFactory.CreateLogger<AniListRatingApi>();
        }

        private async Task<JsonNode?> Authenticated(string query, Dictionary<string, object>? variables = null) {
            if (_userConfig == null) return null;
            var response = await GraphQlHelper.AuthenticatedRequest(_httpClientFactory, _loggerFactory, _serverApplicationHost, _httpContextAccessor, _memoryCache, _delayer, _userConfig, query, ApiName.AniList, variables);
            if (response == null) return null;
            var node = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            if (node?["errors"] is JsonArray errors && errors.Count > 0) {
                _logger.LogWarning("(AniList) GraphQL error: {Errors}", errors.ToJsonString());
            }

            return node?["data"];
        }

        private async Task<JsonNode?> Anonymous(string query, Dictionary<string, object>? variables = null) {
            var response = await GraphQlHelper.Request(_httpClientFactory.CreateClient(NamedClient.Default), _logger, ApiName.AniList, _memoryCache, _delayer, query, variables);
            if (response == null) return null;
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())?["data"];
        }

        /// <summary>
        /// Get an anime together with the authenticated user's list entry and score format.
        /// </summary>
        public Task<JsonNode?> GetMediaWithEntry(int mediaId) {
            string query = $@"query ($id: Int) {{
                Viewer {{ id name mediaListOptions {{ scoreFormat }} }}
                Media(id: $id, type: ANIME) {{
                    {MediaFields}
                    mediaListEntry {{ {EntryFields} }}
                }}
            }}";
            return Authenticated(query, new Dictionary<string, object> { { "id", mediaId } });
        }

        public class FuzzyDateInput {
            public int? Year { get; set; }
            public int? Month { get; set; }
            public int? Day { get; set; }
        }

        public class EntryUpdate {
            public int MediaId { get; set; }
            public string? Status { get; set; }
            /// <summary>Score in the user's own score format.</summary>
            public double? Score { get; set; }
            public int? Progress { get; set; }
            public int? Repeat { get; set; }
            public string? Notes { get; set; }
            public bool? Private { get; set; }
            public FuzzyDateInput? StartedAt { get; set; }
            public FuzzyDateInput? CompletedAt { get; set; }
        }

        /// <summary>
        /// Create or update a list entry. Only the provided fields are sent so untouched values are kept as-is.
        /// </summary>
        public Task<JsonNode?> SaveEntry(EntryUpdate update) {
            var declarations = new List<string> { "$mediaId: Int" };
            var arguments = new List<string> { "mediaId: $mediaId" };
            var variables = new Dictionary<string, object> { { "mediaId", update.MediaId } };

            void Add(string name, string type, object? value) {
                if (value == null) return;
                declarations.Add($"${name}: {type}");
                arguments.Add($"{name}: ${name}");
                variables[name] = value;
            }

            Add("status", "MediaListStatus", update.Status);
            Add("score", "Float", update.Score);
            Add("progress", "Int", update.Progress);
            Add("repeat", "Int", update.Repeat);
            Add("notes", "String", update.Notes);
            Add("private", "Boolean", update.Private);
            Add("startedAt", "FuzzyDateInput", ToFuzzy(update.StartedAt));
            Add("completedAt", "FuzzyDateInput", ToFuzzy(update.CompletedAt));

            string query = $@"mutation ({string.Join(", ", declarations)}) {{
                SaveMediaListEntry({string.Join(", ", arguments)}) {{ {EntryFields} }}
            }}";
            return Authenticated(query, variables);
        }

        private static Dictionary<string, object?>? ToFuzzy(FuzzyDateInput? date) {
            if (date == null) return null;
            return new Dictionary<string, object?> { { "year", date.Year }, { "month", date.Month }, { "day", date.Day } };
        }

        public async Task<bool> DeleteEntry(int entryId) {
            const string query = @"mutation ($id: Int) { DeleteMediaListEntry(id: $id) { deleted } }";
            var data = await Authenticated(query, new Dictionary<string, object> { { "id", entryId } });
            return data?["DeleteMediaListEntry"]?["deleted"]?.GetValue<bool>() == true;
        }

        public Task<JsonNode?> Search(string search) {
            string query = $@"query ($search: String) {{
                Page(perPage: 15) {{
                    media(search: $search, type: ANIME, sort: SEARCH_MATCH) {{ {MediaFields} }}
                }}
            }}";
            return Anonymous(query, new Dictionary<string, object> { { "search", search } });
        }

        /// <summary>
        /// Best guess for a title: first search match, preferring the expected format.
        /// </summary>
        public async Task<int?> SearchFirstId(string search, bool movie) {
            const string query = @"query ($search: String) {
                Page(perPage: 10) { media(search: $search, type: ANIME, sort: SEARCH_MATCH) { id format } }
            }";
            var data = await Anonymous(query, new Dictionary<string, object> { { "search", search } });
            var media = data?["Page"]?["media"]?.AsArray().Where(node => node != null).ToList();
            if (media == null || media.Count == 0) return null;

            string[] preferred = movie ? new[] { "MOVIE" } : new[] { "TV", "TV_SHORT", "ONA" };
            var match = media.FirstOrDefault(node => preferred.Contains(node!["format"]?.GetValue<string>())) ?? media[0];
            return match!["id"]?.GetValue<int>();
        }

        /// <summary>
        /// Follow the sequel chain <paramref name="steps"/> times, preferring TV-like sequels.
        /// </summary>
        public async Task<int?> FollowSequels(int mediaId, int steps) {
            const string query = @"query ($id: Int) {
                Media(id: $id) { relations { edges { relationType node { id type format } } } }
            }";
            int current = mediaId;
            for (int i = 0; i < steps; i++) {
                var data = await Anonymous(query, new Dictionary<string, object> { { "id", current } });
                var sequels = data?["Media"]?["relations"]?["edges"]?.AsArray()
                    .Where(edge => edge?["relationType"]?.GetValue<string>() == "SEQUEL" && edge["node"]?["type"]?.GetValue<string>() == "ANIME")
                    .Select(edge => edge!["node"]!)
                    .ToList();
                if (sequels == null || sequels.Count == 0) return null;
                var next = sequels.FirstOrDefault(node => node["format"]?.GetValue<string>() is "TV" or "TV_SHORT" or "ONA") ?? sequels[0];
                current = next["id"]!.GetValue<int>();
            }

            return current;
        }
    }
}
