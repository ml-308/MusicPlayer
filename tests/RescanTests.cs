using System;
using System.Collections.Generic;
using System.IO;
using MusicPlayer;

internal static class RescanTests
{
    public static void Run()
    {
        UnchangedWithHashIsNoop();
        MetadataChangeWithSameContentSkipsTags();
        ContentChangeRefreshesTags();
        MissingHashIsBackfilled();
        NewFileGetsHash();
        OfflineFileIsKept();
        PrefilledCacheWithOldTagsIsRefreshed();
        OfflineReturnWithSameHashLoadsTags();
        ZeroByteFileClearsOldHash();
        Console.WriteLine("PASS rescan");
    }

    static Track MakeOld(string audio, Settings s, bool withHash)
    {
        Track t = Library.MakeTrack(audio);
        Library.FillTags(t, null, s);
        if (withHash) t.Hash = Library.Sha256OfFile(audio);
        return t;
    }

    static RescanResult RunOne(string dir, Track old, out Settings s, out TagCache cache)
    {
        s = new Settings();
        s.UseCache = true;
        cache = new TagCache();
        List<Track> snapshot = new List<Track>();
        if (old != null) snapshot.Add(old);
        List<string> folders = new List<string>();
        folders.Add(dir);
        return RescanRunner.Run(snapshot, folders, s, cache);
    }

    static void UnchangedWithHashIsNoop()
    {
        string dir = TestSupport.NewTempDir("rescan-noop");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Old lyric"));
            Settings s;
            TagCache cache;
            Settings seed = new Settings();
            Track old = MakeOld(audio, seed, true);
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "noop: no error");
            TestSupport.Assert(r.Added.Count == 0 && r.Updated.Count == 0 && r.FileInfo.Count == 0,
                "unchanged file with hash is a no-op");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void MetadataChangeWithSameContentSkipsTags()
    {
        string dir = TestSupport.NewTempDir("rescan-meta");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Same body"));
            Settings seed = new Settings();
            Track old = MakeOld(audio, seed, true);
            string hash = old.Hash;
            File.SetLastWriteTimeUtc(audio, File.GetLastWriteTimeUtc(audio).AddHours(2));

            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "metadata change: no error");
            TestSupport.Assert(r.Updated.Count == 0, "same content is not reported as a tag update");
            TestSupport.Assert(r.FileInfo.Count == 1 && r.FileInfo[0].Old == old
                && string.Equals(r.FileInfo[0].Hash, hash, StringComparison.OrdinalIgnoreCase),
                "same content only refreshes file info");
            TestSupport.Assert(r.BackfilledHashes == 0, "known hash is reused, not re-hashed as backfill");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void ContentChangeRefreshesTags()
    {
        string dir = TestSupport.NewTempDir("rescan-content");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Old lyric"));
            Settings seed = new Settings();
            Track old = MakeOld(audio, seed, true);

            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Changed lyric with more text"));
            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "content change: no error");
            TestSupport.Assert(r.Updated.Count == 1 && r.Updated[0].Old == old, "changed content is reported");
            string expectedHash = Library.Sha256OfFile(audio);
            TestSupport.Assert(string.Equals(r.Updated[0].Fresh.Hash, expectedHash, StringComparison.OrdinalIgnoreCase),
                "changed content records the new hash");
            TestSupport.Assert(r.Updated[0].Fresh.Lyrics.IndexOf("Changed lyric", StringComparison.Ordinal) >= 0,
                "changed content reloads tags and embedded lyrics");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void MissingHashIsBackfilled()
    {
        string dir = TestSupport.NewTempDir("rescan-backfill");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Backfill me"));
            Settings seed = new Settings();
            Track old = MakeOld(audio, seed, false);
            TestSupport.Assert(old.Hash.Length == 0, "precondition: no hash");

            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "backfill: no error");
            TestSupport.Assert(r.Updated.Count == 0, "backfill does not reload tags");
            TestSupport.Assert(r.FileInfo.Count == 1 && r.BackfilledHashes == 1, "missing hash is backfilled");
            TestSupport.Assert(string.Equals(r.FileInfo[0].Hash, Library.Sha256OfFile(audio), StringComparison.OrdinalIgnoreCase),
                "backfilled hash matches file");
            TestSupport.Assert(r.FileInfo[0].Old == old && old.Hash.Length == 0,
                "runner returns pending update; UI applies it later");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void NewFileGetsHash()
    {
        string dir = TestSupport.NewTempDir("rescan-new");
        try
        {
            string audio = Path.Combine(dir, "new.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]New file"));
            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, null, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "new file: no error");
            TestSupport.Assert(r.Added.Count == 1 && r.ScannedFiles == 1, "new file is added");
            TestSupport.Assert(string.Equals(r.Added[0].Hash, Library.Sha256OfFile(audio), StringComparison.OrdinalIgnoreCase),
                "new file records hash");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void PrefilledCacheWithOldTagsIsRefreshed()
    {
        string dir = TestSupport.NewTempDir("rescan-prefilled-cache");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Old lyric"));
            Settings s = new Settings();
            s.UseCache = true;
            TagCache cache = new TagCache();
            Track old = Library.MakeTrack(audio);
            Library.FillTags(old, cache, s);   // 缓存里已有旧标签和旧内嵌歌词
            old.Hash = Library.Sha256OfFile(audio);
            TagInfo cachedBefore = cache.Get(audio, old.Size, File.GetLastWriteTimeUtc(audio));
            TestSupport.Assert(cachedBefore != null && cachedBefore.Lyrics.IndexOf("Old lyric", StringComparison.Ordinal) >= 0,
                "precondition: cache holds old tags");

            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Changed lyric with more text"));
            List<Track> snapshot = new List<Track>();
            snapshot.Add(old);
            List<string> folders = new List<string>();
            folders.Add(dir);
            RescanResult r = RescanRunner.Run(snapshot, folders, s, cache);
            TestSupport.Assert(r.Error.Length == 0, "prefilled cache: no error");
            TestSupport.Assert(r.Updated.Count == 1, "changed content reloads tags with a warm cache");
            TestSupport.Assert(r.Updated[0].Fresh.Lyrics.IndexOf("Changed lyric", StringComparison.Ordinal) >= 0,
                "prefilled cache must not reuse old embedded lyrics");
            long newSize = new FileInfo(audio).Length;
            DateTime newWrite = File.GetLastWriteTimeUtc(audio);
            TagInfo cachedAfter = cache.Get(audio, newSize, newWrite);
            TestSupport.Assert(cachedAfter != null && cachedAfter.Lyrics.IndexOf("Changed lyric", StringComparison.Ordinal) >= 0,
                "tag cache is refreshed after content change");
            TestSupport.Assert(string.Equals(cache.GetHash(audio, newSize, newWrite),
                Library.Sha256OfFile(audio), StringComparison.OrdinalIgnoreCase), "cache hash updated");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void OfflineReturnWithSameHashLoadsTags()
    {
        string dir = TestSupport.NewTempDir("rescan-offline-return");
        try
        {
            string audio = Path.Combine(dir, "returned.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Back again"));
            // 模拟启动时文件不在：保留了路径/哈希，但从未读过标签。
            Track old = Library.MakeTrack(audio);
            old.Hash = Library.Sha256OfFile(audio);
            old.IsOffline = true;
            old.TagsLoaded = false;
            old.LyricsKnown = false;
            old.TagsFailed = false;
            old.Title = "";
            old.Artist = "";
            old.Lyrics = "";
            Settings s = new Settings();
            s.UseCache = true;
            TagCache cache = new TagCache();
            List<Track> snapshot = new List<Track>();
            snapshot.Add(old);
            List<string> folders = new List<string>();
            folders.Add(dir);
            RescanResult r = RescanRunner.Run(snapshot, folders, s, cache);
            TestSupport.Assert(r.Error.Length == 0, "offline return: no error");
            TestSupport.Assert(r.Updated.Count == 1, "offline return reloads tags when old tags were never loaded");
            TestSupport.Assert(!r.Updated[0].Fresh.IsOffline && r.Updated[0].Fresh.TagsLoaded
                && r.Updated[0].Fresh.Lyrics.IndexOf("Back again", StringComparison.Ordinal) >= 0,
                "offline return restores tags and online state");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void ZeroByteFileClearsOldHash()
    {
        string dir = TestSupport.NewTempDir("rescan-zero");
        try
        {
            string audio = Path.Combine(dir, "a.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Old lyric"));
            Settings seed = new Settings();
            Track old = MakeOld(audio, seed, true);
            File.WriteAllBytes(audio, new byte[0]);
            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "zero-byte: no error");
            TestSupport.Assert(r.Updated.Count == 1 && r.Updated[0].Fresh.Size == 0, "zero-byte file is reported");
            TestSupport.Assert(r.Updated[0].Fresh.Hash.Length == 0, "old hash is not carried onto an unhashed new file");
        }
        finally { TestSupport.DeleteDir(dir); }
    }

    static void OfflineFileIsKept()
    {
        string dir = TestSupport.NewTempDir("rescan-offline");
        try
        {
            string missing = Path.Combine(dir, "gone.mp3");
            Track old = new Track();
            old.Path = missing;
            old.Size = 123;
            old.MTime = 456;
            old.Hash = "abc";
            Settings s;
            TagCache cache;
            RescanResult r = RunOne(dir, old, out s, out cache);
            TestSupport.Assert(r.Error.Length == 0, "offline: no error");
            TestSupport.Assert(r.Updated.Count == 1 && r.Updated[0].Old == old, "offline transition is reported");
            TestSupport.Assert(r.Updated[0].Fresh.IsOffline && r.Updated[0].Fresh.Size == 123
                && r.Updated[0].Fresh.MTime == 456 && r.Updated[0].Fresh.Hash == "abc",
                "offline track keeps record and metadata");
            TestSupport.Assert(r.FileInfo.Count == 0, "offline transition is not a file-info refresh");
        }
        finally { TestSupport.DeleteDir(dir); }
    }
}
