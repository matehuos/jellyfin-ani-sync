#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using jellyfin_ani_sync.Api.Anilist;
using jellyfin_ani_sync.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace jellyfin_ani_sync.Helpers {
    /// <summary>
    /// Works out which AniList anime a Jellyfin series / season / episode / movie corresponds to.
    /// </summary>
    public class AniListItemResolver {
        private static int _mappingVersion;

        public class Resolution {
            public int AniListId { get; set; }

            /// <summary>manual, metadata, anidb or search.</summary>
            public string Source { get; set; } = string.Empty;
        }

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILoggerFactory _loggerFactory;
        private readonly IApplicationPaths _applicationPaths;
        private readonly IMemoryCache _memoryCache;
        private readonly AniListRatingApi _api;
        private readonly ILogger _logger;

        public AniListItemResolver(IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory, IApplicationPaths applicationPaths, IMemoryCache memoryCache, AniListRatingApi api) {
            _httpClientFactory = httpClientFactory;
            _loggerFactory = loggerFactory;
            _applicationPaths = applicationPaths;
            _memoryCache = memoryCache;
            _api = api;
            _logger = loggerFactory.CreateLogger<AniListItemResolver>();
        }

        /// <summary>
        /// Invalidate every cached resolution (called whenever a manual mapping changes).
        /// </summary>
        public static void InvalidateCache() => Interlocked.Increment(ref _mappingVersion);

        /// <summary>
        /// The item a manual mapping is stored against: the season for episodes, otherwise the item itself.
        /// </summary>
        public static BaseItem? GetMappingTarget(BaseItem item) => item switch {
            Episode episode => (BaseItem?)episode.Season ?? episode.Series,
            Season or Series or Movie => item,
            _ => null
        };

        /// <summary>
        /// Look up a manual mapping that applies to this item. Series level mappings apply to season 1.
        /// </summary>
        public static int? GetManualMapping(BaseItem item) {
            var mappings = Plugin.Instance?.PluginConfiguration.AniListMappings;
            if (mappings == null || mappings.Length == 0) return null;

            var candidates = new List<Guid>();
            switch (item) {
                case Movie movie:
                    candidates.Add(movie.Id);
                    break;
                case Episode episode:
                    if (episode.Season != null) candidates.Add(episode.Season.Id);
                    if (episode.Series != null && (episode.Season?.IndexNumber ?? 1) == 1) candidates.Add(episode.Series.Id);
                    break;
                case Season season:
                    candidates.Add(season.Id);
                    if ((season.IndexNumber ?? 1) == 1 && season.Series != null) candidates.Add(season.Series.Id);
                    break;
                case Series series:
                    candidates.Add(series.Id);
                    var firstSeason = FirstSeason(series);
                    if (firstSeason != null) candidates.Add(firstSeason.Id);
                    break;
            }

            foreach (var candidate in candidates) {
                var mapping = mappings.FirstOrDefault(m => m.ItemId == candidate);
                if (mapping != null) return mapping.AniListId;
            }

            return null;
        }

        public static bool HasDirectMapping(BaseItem target) =>
            Plugin.Instance?.PluginConfiguration.AniListMappings?.Any(m => m.ItemId == target.Id) == true;

        private static Season? FirstSeason(Series series) {
            var seasons = series.Children.OfType<Season>().ToList();
            return seasons.FirstOrDefault(s => s.IndexNumber == 1) ?? seasons.Where(s => s.IndexNumber > 0).OrderBy(s => s.IndexNumber).FirstOrDefault();
        }

        private static Episode? FirstEpisode(Season season) {
            var episodes = season.Children.OfType<Episode>().ToList();
            if (episodes.Count == 0 && season.Series != null) {
                episodes = season.Series.GetRecursiveChildren().OfType<Episode>()
                    .Where(e => e.ParentIndexNumber == season.IndexNumber)
                    .ToList();
            }

            return episodes.Where(e => e.IndexNumber != null).OrderBy(e => e.IndexNumber).FirstOrDefault();
        }

        public async Task<Resolution?> Resolve(BaseItem item, bool skipCache = false) {
            string cacheKey = $"anisync-anilist-resolve-{_mappingVersion}-{item.Id}";
            if (!skipCache && _memoryCache.TryGetValue(cacheKey, out Resolution? cached)) return cached;

            Resolution? resolution;
            try {
                resolution = await ResolveUncached(item);
            } catch (Exception e) {
                _logger.LogError(e, "(AniList) Error while resolving AniList ID for {Name}", item.Name);
                return null;
            }

            if (resolution != null) {
                _memoryCache.Set(cacheKey, resolution, TimeSpan.FromHours(6));
            }

            return resolution;
        }

        private async Task<Resolution?> ResolveUncached(BaseItem item) {
            int? manual = GetManualMapping(item);
            if (manual != null) return new Resolution { AniListId = manual.Value, Source = "manual" };

            if (item is Movie movie) {
                if (TryGetInt(movie.ProviderIds, "AniList", out int movieAniListId)) return new Resolution { AniListId = movieAniListId, Source = "metadata" };
                if (TryGetInt(movie.ProviderIds, "Anidb", out int movieAniDbId)) {
                    int? fromArm = await FromArm(movieAniDbId);
                    if (fromArm != null) return new Resolution { AniListId = fromArm.Value, Source = "anidb" };
                }

                int? movieSearch = await _api.SearchFirstId(movie.Name, true);
                if (movieSearch == null && !string.IsNullOrEmpty(movie.OriginalTitle)) movieSearch = await _api.SearchFirstId(movie.OriginalTitle, true);
                return movieSearch != null ? new Resolution { AniListId = movieSearch.Value, Source = "search" } : null;
            }

            Series? series = item switch {
                Series s => s,
                Season s => s.Series,
                Episode e => e.Series,
                _ => null
            };
            if (series == null) return null;

            Season? season = item switch {
                Season s => s,
                Episode e => e.Season,
                _ => FirstSeason(series)
            };
            int seasonIndex = season?.IndexNumber ?? 1;

            // 1. AniList IDs written by a metadata provider
            if (season != null && TryGetInt(season.ProviderIds, "AniList", out int seasonAniListId)) {
                return new Resolution { AniListId = seasonAniListId, Source = "metadata" };
            }

            if (seasonIndex == 1 && TryGetInt(series.ProviderIds, "AniList", out int seriesAniListId)) {
                return new Resolution { AniListId = seriesAniListId, Source = "metadata" };
            }

            // 2. AniDB / TVDB -> AniDB (anime-lists) -> AniList (ARM)
            bool hasAniDbRoute = AnimeListHelpers.HasProviderId(series.ProviderIds, "Tvdb") ||
                                 AnimeListHelpers.HasProviderId(series.ProviderIds, "Anidb") ||
                                 (season != null && AnimeListHelpers.HasProviderId(season.ProviderIds, "Anidb"));
            if (hasAniDbRoute && season != null) {
                Episode? episode = item as Episode ?? FirstEpisode(season);
                if (episode?.IndexNumber != null) {
                    var animeListXml = await AnimeListHelpers.GetAnimeListFileContents(_logger, _loggerFactory, _httpClientFactory, _applicationPaths);
                    var (aniDbId, _) = await AnimeListHelpers.GetAniDbId(_logger, episode, episode.IndexNumber.Value, seasonIndex, animeListXml);
                    if (aniDbId != null) {
                        int? fromArm = await FromArm(aniDbId.Value);
                        if (fromArm != null) return new Resolution { AniListId = fromArm.Value, Source = "anidb" };
                    }
                }
            }

            // 3. Title search, then walk the sequel chain for later seasons
            int? searchId = await _api.SearchFirstId(series.Name, false);
            if (searchId == null && !string.IsNullOrEmpty(series.OriginalTitle)) searchId = await _api.SearchFirstId(series.OriginalTitle, false);
            if (searchId == null) return null;

            if (seasonIndex > 1) {
                searchId = await _api.FollowSequels(searchId.Value, seasonIndex - 1);
                if (searchId == null) return null;
            }

            return new Resolution { AniListId = searchId.Value, Source = "search" };
        }

        private async Task<int?> FromArm(int aniDbId) {
            var ids = await AnimeOfflineDatabaseHelpers.GetProviderIdsFromMetadataProvider(_httpClientFactory.CreateClient(NamedClient.Default), _logger, aniDbId, AnimeOfflineDatabaseHelpers.Source.Anidb);
            return ids?.Anilist is > 0 ? ids.Anilist : null;
        }

        private static bool TryGetInt(Dictionary<string, string>? providerIds, string key, out int value) {
            value = 0;
            return providerIds != null && AnimeListHelpers.TryGetProviderId(providerIds, key, out string raw) && int.TryParse(raw, out value) && value > 0;
        }
    }
}
