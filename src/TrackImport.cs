using System;
using System.Collections.Generic;
using System.IO;

namespace MusicPlayer
{
    // One index per background import. Hash only when an equal-size candidate exists.
    internal sealed class TrackImport
    {
        readonly HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<long, List<string>> bySize = new Dictionary<long, List<string>>();
        readonly Dictionary<string, string> hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public TrackImport(IEnumerable<Track> existing)
        {
            foreach (Track track in existing)
            {
                string path = PathKey(track.Path);
                if (path.Length == 0 || track.IsOffline) continue;
                if (paths.Add(path)) Index(path, track.Size);
            }
        }

        public static string PathKey(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                path = path.Replace('/', '\\');
                if (!Path.IsPathRooted(path)) path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path);
                return Path.GetFullPath(path);
            }
            catch (ArgumentException) { return ""; }
            catch (NotSupportedException) { return ""; }
            catch (IOException) { return ""; }
        }

        public bool TryAdd(Track candidate)
        {
            string path = PathKey(candidate.Path);
            if (path.Length == 0 || paths.Contains(path)) return false;
            List<string> peers;
            if (candidate.Size > 0 && bySize.TryGetValue(candidate.Size, out peers))
            {
                string digest = Digest(path);
                candidate.Hash = digest;
                if (digest.Length > 0)
                    foreach (string peer in peers)
                        if (string.Equals(digest, Digest(peer), StringComparison.Ordinal)) return false;
            }
            paths.Add(path);
            Index(path, candidate.Size);
            return true;
        }

        void Index(string path, long size)
        {
            if (size <= 0) return;
            List<string> peers;
            if (!bySize.TryGetValue(size, out peers)) bySize[size] = peers = new List<string>();
            peers.Add(path);
        }

        string Digest(string path)
        {
            string hash;
            if (!hashes.TryGetValue(path, out hash)) hashes[path] = hash = Library.Sha256OfFile(path);
            return hash;
        }
    }
}
