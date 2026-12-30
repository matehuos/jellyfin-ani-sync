using System;

namespace jellyfin_ani_sync.Models {
    /// <summary>
    /// A manual link between a Jellyfin item (series, season or movie) and an AniList anime.
    /// Takes precedence over every automatic detection method, both for the web UI and for syncing.
    /// </summary>
    public class AniListMapping {
        /// <summary>
        /// The Jellyfin item ID (series, season or movie).
        /// </summary>
        public Guid ItemId { get; set; }

        /// <summary>
        /// The AniList media ID.
        /// </summary>
        public int AniListId { get; set; }

        /// <summary>
        /// Human readable title, only stored to make the config file readable.
        /// </summary>
        public string Title { get; set; }
    }
}
