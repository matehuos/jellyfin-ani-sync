#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace jellyfin_ani_sync.Helpers {
    /// <summary>
    /// In-memory queue of "you just finished this anime, rate it?" prompts, consumed by the web client.
    /// </summary>
    public static class RatingPromptQueue {
        private const int MaxPerUser = 10;
        private static readonly TimeSpan Ttl = TimeSpan.FromHours(12);
        private static readonly ConcurrentDictionary<Guid, List<RatingPrompt>> Prompts = new();

        public class RatingPrompt {
            public int MediaId { get; set; }
            public string? Title { get; set; }
            public DateTime CreatedAt { get; set; }
        }

        public static void Enqueue(Guid userId, int mediaId, string? title) {
            var list = Prompts.GetOrAdd(userId, _ => new List<RatingPrompt>());
            lock (list) {
                list.RemoveAll(prompt => prompt.MediaId == mediaId || DateTime.UtcNow - prompt.CreatedAt > Ttl);
                list.Add(new RatingPrompt { MediaId = mediaId, Title = title, CreatedAt = DateTime.UtcNow });
                if (list.Count > MaxPerUser) list.RemoveRange(0, list.Count - MaxPerUser);
            }
        }

        /// <summary>
        /// Returns and removes all pending prompts of a user.
        /// </summary>
        public static List<RatingPrompt> Drain(Guid userId) {
            if (!Prompts.TryGetValue(userId, out var list)) return new List<RatingPrompt>();
            lock (list) {
                var result = list.Where(prompt => DateTime.UtcNow - prompt.CreatedAt <= Ttl).ToList();
                list.Clear();
                return result;
            }
        }
    }
}
