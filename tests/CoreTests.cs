using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MusicPlayer;

internal static class CoreTests
{
    public static void Run()
    {
        JsonTests();
        DataFilesTests();
        SettingsTests();
        PlaylistStoreTests();
        PlaylistDirectoryTests();
        PlaylistMigrationTests();
        TagCacheLyricsTests();
        PlaylistBehaviourTests();
        PlaylistDedupeRuleTests();
        TextDecodeTests();
        Console.WriteLine("PASS core");
    }

    static void JsonTests()
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["name"] = "轻\"音\n";
        d["flag"] = true;
        d["count"] = 42L;
        d["list"] = new List<object> { "a", 1L, null };
        string encoded = Json.Encode(d);
        Dictionary<string, object> back = Json.AsObj(Json.Decode(encoded));
        TestSupport.Assert(back != null, "json object roundtrip");
        TestSupport.AssertEquals("轻\"音\n", Json.GetStr(back, "name", ""), "json string escapes");
        TestSupport.Assert(Json.GetBool(back, "flag", false), "json bool");
        TestSupport.Assert(Json.GetLong(back, "count", 0) == 42, "json number");
        List<object> list = back["list"] as List<object>;
        TestSupport.Assert(list != null && list.Count == 3 && (string)list[0] == "a" && (list[2] == null), "json array");

        ExpectFormat("{\"a\":1,\"a\":2}", "duplicate key");
        ExpectFormat("{\"a\":1} trailing", "trailing data");
        ExpectFormat("{\"a\":01}", "leading zero");
        ExpectFormat("", "empty input");

        StringBuilder deep = new StringBuilder();
        for (int i = 0; i < 70; i++) deep.Append('[');
        deep.Append('0');
        for (int i = 0; i < 70; i++) deep.Append(']');
        ExpectFormat(deep.ToString(), "excessive nesting");
        Console.WriteLine("ok json");
    }

    static void ExpectFormat(string json, string what)
    {
        bool threw = false;
        try { Json.Decode(json); }
        catch (FormatException) { threw = true; }
        TestSupport.Assert(threw, "json should be rejected: " + what);
    }

    // 与 DataFiles.Save/TryLoad 的泛型委托匹配的最小读取器：JSON 文档必须是一个字符串。
    static bool ReadStringDocument(object document, out string data)
    {
        data = document as string;
        return data != null;
    }

    static void DataFilesTests()
    {
        string dir = TestSupport.NewTempDir("datafiles");
        try
        {
            DataFiles.ReadDocument<string> read = ReadStringDocument;
            string file = Path.Combine(dir, "state.json");
            TestSupport.Assert(DataFiles.Save<string>(file, Json.Encode("v1"), read), "first save");
            TestSupport.Assert(DataFiles.Save<string>(file, Json.Encode("v2"), read), "second save");
            TestSupport.Assert(File.Exists(file + DataFiles.BackupSuffix), "backup created");

            string value;
            TestSupport.Assert(DataFiles.TryLoad<string>(file, read, out value) && value == "v2", "load latest");

            // 主文件损坏时，通用读取回退到上一代有效备份。
            File.WriteAllText(file, "{broken", new UTF8Encoding(false));
            TestSupport.Assert(DataFiles.TryLoad<string>(file, read, out value) && value == "v1", "fallback to backup");

            DataFiles.FileHealth health;
            TestSupport.Assert(!DataFiles.TryLoadPrimary<string>(file, read, out value, out health)
                && health == DataFiles.FileHealth.Damaged, "primary health reports damaged");

            // 主文件损坏、备份有效：允许保存新的一代（备份保持原样）。
            TestSupport.Assert(DataFiles.Save<string>(file, Json.Encode("v3"), read), "save over damaged primary");
            TestSupport.Assert(DataFiles.TryLoadPrimary<string>(file, read, out value, out health)
                && health == DataFiles.FileHealth.Valid && value == "v3", "new primary valid");

            // 主文件和备份都损坏：拒绝保存，避免悄悄覆盖唯一可能可用的数据。
            File.WriteAllText(file, "broken", new UTF8Encoding(false));
            File.WriteAllText(file + DataFiles.BackupSuffix, "broken", new UTF8Encoding(false));
            TestSupport.Assert(!DataFiles.Save<string>(file, Json.Encode("v4"), read), "refuse when both damaged");

            // UTF-16（带 BOM）的文件仍可读。
            string utf16 = Path.Combine(dir, "utf16.json");
            File.WriteAllText(utf16, Json.Encode("utf16"), Encoding.Unicode);
            TestSupport.Assert(DataFiles.TryLoadPrimary<string>(utf16, read, out value, out health)
                && health == DataFiles.FileHealth.Valid && value == "utf16", "utf16 BOM read");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("ok datafiles");
    }

    static void SettingsTests()
    {
        string dir = TestSupport.NewTempDir("settings");
        try
        {
            string file = Path.Combine(dir, "cfg.json");
            Settings s = new Settings();
            s.Volume = 37;
            s.PlayMode = "shuffle";
            s.Theme = "light";
            s.Recursive = false;
            s.UseCache = false;
            s.ShowCover = false;
            s.ShowTrackDetails = true;
            s.Folders.Add("C:\\Music");
            s.ExcludeDirs.Add("temp");
            s.LyricsDirs.Add("C:\\Lyrics");
            s.FolderRecursion["C:\\Music"] = false;
            s.LyricsEnabled = false;
            s.LyricsFontSize = 44;
            s.LyricsOpacity = 42;
            s.LyricsLocked = true;
            s.LyricsX = 10; s.LyricsY = 20; s.LyricsW = 333; s.LyricsH = 99;
            s.MiniAuto = false; s.MiniIdleSeconds = 77;
            s.CheckUpdateOnStart = false;
            s.ActivePlaylist = "CH";
            s.DataVersion = 1;
            s.SleepTimerMinutes = 15;
            s.HistoryLength = 77;
            s.SeekStep = 9;
            s.StopAfterCurrent = true;
            string testPlaylistDir = Path.Combine(dir, "lists");
            s.PlaylistDir = testPlaylistDir;
            string testLegacyFile = Path.Combine(dir, "sync", "my.json");
            s.PlaylistFile = testLegacyFile;

            Settings legacyPathSettings = new Settings();
            legacyPathSettings.PlaylistFile = testLegacyFile;
            TestSupport.Assert(string.Equals(legacyPathSettings.ResolvePlaylistDir(),
                Path.Combine(dir, "sync", "playlists"), StringComparison.OrdinalIgnoreCase),
                "old custom playlist file maps to a sibling playlists folder");
            Settings freshSettings = new Settings();
            TestSupport.Assert(string.Equals(freshSettings.ResolvePlaylistDir(), PlaylistStore.DefaultPlaylistsDir,
                StringComparison.OrdinalIgnoreCase), "default playlist directory");

            TestSupport.Assert(s.Save(file), "settings save");
            Settings l = Settings.Load(file);
            TestSupport.Assert(l.Volume == 37 && l.PlayMode == "shuffle" && l.Theme == "light"
                && !l.Recursive && !l.UseCache && !l.ShowCover && l.ShowTrackDetails, "settings scalar fields");
            TestSupport.Assert(l.Folders.Count == 1 && l.Folders[0] == "C:\\Music"
                && l.ExcludeDirs.Count == 1 && l.LyricsDirs.Count == 1, "settings lists");
            bool recursive;
            TestSupport.Assert(l.FolderRecursion.TryGetValue(TrackImport.PathKey("C:\\Music"), out recursive) && !recursive,
                "per-folder recursion option");
            TestSupport.Assert(!l.LyricsEnabled && l.LyricsFontSize == 44 && l.LyricsOpacity == 42
                && l.LyricsLocked && l.LyricsX == 10 && l.LyricsY == 20 && l.LyricsW == 333 && l.LyricsH == 99,
                "lyrics settings");
            TestSupport.Assert(!l.MiniAuto && l.MiniIdleSeconds == 77 && !l.CheckUpdateOnStart
                && l.ActivePlaylist == "CH" && l.DataVersion == 1 && l.SleepTimerMinutes == 15
                && l.HistoryLength == 77 && l.SeekStep == 9 && l.StopAfterCurrent, "state settings");
            TestSupport.Assert(l.PlaylistDir == testPlaylistDir && l.PlaylistFile == testLegacyFile,
                "playlist folder and legacy path fields round-trip");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("ok settings");
    }

    static void PlaylistStoreTests()
    {
        string dir = TestSupport.NewTempDir("playlists");
        try
        {
            string file = Path.Combine(dir, "playlists.json");
            string path = "C:\\Music\\a.mp3";
            PlaylistDef pd = new PlaylistDef("我的收藏");
            pd.Paths.Add(path);
            pd.SetHash(path, "hash-a");
            PlaylistEntry e = new PlaylistEntry();
            e.Title = "A";
            e.Artist = "Artist";
            e.Album = "Album";
            e.AlbumArtist = "AA";
            e.Genre = "Pop";
            e.Duration = 123.456;
            e.Size = 1000;
            e.MTime = 2000;
            e.Bitrate = 320;
            e.SampleRate = 44100;
            e.Year = 2024;
            e.TrackNo = 3;
            e.DiscNo = 1;
            e.Channels = 2;
            e.Tags = true;
            pd.SetEntry(path, e);
            List<PlaylistDef> defs = new List<PlaylistDef>();
            defs.Add(pd);
            TestSupport.Assert(PlaylistStore.Save(file, defs), "playlist save");

            List<PlaylistDef> loaded;
            TestSupport.Assert(PlaylistStore.TryLoad(file, out loaded) && loaded.Count == 1, "playlist load");
            TestSupport.Assert(loaded[0].Name == "我的收藏" && loaded[0].Paths.Count == 1
                && loaded[0].Paths[0] == path && loaded[0].HashOf(path) == "hash-a", "playlist fields");
            PlaylistEntry le = loaded[0].EntryOf(path);
            TestSupport.Assert(le != null && le.Title == "A" && le.Artist == "Artist" && le.Album == "Album"
                && le.Duration > 123.45 && le.Duration < 123.46 && le.Tags && le.TrackNo == 3, "playlist entry fields");
            Track t = new Track();
            le.ApplyTo(t);
            TestSupport.Assert(t.Title == "A" && t.Artist == "Artist" && t.TagsLoaded,
                "playlist entry can describe a track without a library");

            // 旧格式（只有 name/tracks/hashes）仍可读取。
            string legacyFile = Path.Combine(dir, "legacy.json");
            Dictionary<string, object> root = new Dictionary<string, object>();
            Dictionary<string, object> oldPlaylist = new Dictionary<string, object>();
            oldPlaylist["name"] = "Old";
            oldPlaylist["tracks"] = new List<object> { "C:\\m\\x.mp3" };
            oldPlaylist["hashes"] = new Dictionary<string, object>();
            root["playlists"] = new List<object> { oldPlaylist };
            File.WriteAllText(legacyFile, Json.Encode(root), new UTF8Encoding(false));
            List<PlaylistDef> legacy;
            TestSupport.Assert(PlaylistStore.TryLoad(legacyFile, out legacy) && legacy.Count == 1
                && legacy[0].Name == "Old" && legacy[0].Paths.Count == 1 && legacy[0].Entries.Count == 0,
                "legacy playlist format");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("ok playlist store");
    }

    static void PlaylistDirectoryTests()
    {
        string root = TestSupport.NewTempDir("playlist-dir");
        try
        {
            string dir = Path.Combine(root, "playlists");
            PlaylistDef a = new PlaylistDef("A");
            a.Paths.Add(Path.Combine(root, "Music", "a.mp3"));
            PlaylistEntry ea = new PlaylistEntry();
            ea.Title = "A1";
            a.SetEntry(a.Paths[0], ea);
            PlaylistDef b = new PlaylistDef("B");
            b.Paths.Add(Path.Combine(root, "Music", "b.mp3"));
            string error;
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(dir, a, new List<string>(), out error),
                "save playlist A: " + error);
            TestSupport.Assert(!string.IsNullOrEmpty(a.FileName)
                && a.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "A gets a JSON filename");
            List<string> reserved = new List<string>();
            reserved.Add(a.FileName);
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(dir, b, reserved, out error),
                "save playlist B: " + error);
            TestSupport.Assert(!string.Equals(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase),
                "independent files have distinct names");
            string fileA = Path.Combine(dir, a.FileName);
            string fileB = Path.Combine(dir, b.FileName);
            TestSupport.Assert(File.Exists(fileA) && File.Exists(fileB), "two independent JSON files exist");
            string jsonA = File.ReadAllText(fileA, Encoding.UTF8);
            Dictionary<string, object> docA = Json.AsObj(Json.Decode(jsonA));
            TestSupport.Assert(Json.GetStr(docA, "name", "") == "A", "A file contains only playlist A");
            TestSupport.Assert(jsonA.IndexOf("b.mp3", StringComparison.Ordinal) < 0, "A file does not contain B tracks");

            PlaylistStore.PlaylistLoadReport report;
            List<PlaylistDef> loaded = PlaylistStore.LoadDirectory(dir, out report);
            TestSupport.Assert(report.DataFiles == 2 && report.DamagedFiles.Count == 0
                && report.DuplicateFiles.Count == 0, "directory load report is clean");
            TestSupport.Assert(loaded.Count == 2 && loaded[0].Name == "A" && loaded[1].Name == "B",
                "directory loads all playlists");
            TestSupport.Assert(loaded[0].FileName == a.FileName && loaded[1].FileName == b.FileName,
                "loaded playlists remember file names");
            TestSupport.Assert(loaded[0].Entries.Count == 1, "entries survive independent file round-trip");

            // 一个歌单文件损坏只影响它自己，另一个照常加载
            File.WriteAllText(fileA, "{broken", new UTF8Encoding(false));
            loaded = PlaylistStore.LoadDirectory(dir, out report);
            TestSupport.Assert(loaded.Count == 1 && loaded[0].Name == "B", "damaged playlist does not affect others");
            TestSupport.Assert(report.DamagedFiles.Count == 1 && report.DataFiles == 2, "damaged file is reported");
            // 保存 B 不触碰 A 的损坏文件
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(dir, loaded[0], new List<string>(), out error),
                "resave B: " + error);
            TestSupport.Assert(File.ReadAllText(fileA, Encoding.UTF8) == "{broken", "saving B leaves A untouched");
            // 删除 B 只删除 B 自己的文件
            TestSupport.Assert(PlaylistStore.DeletePlaylistFile(dir, loaded[0], out error),
                "delete B file: " + error);
            TestSupport.Assert(!File.Exists(fileB) && File.Exists(fileA), "deleting B leaves A file");
            TestSupport.Assert(!PlaylistStore.HasMarker(dir), "marker is not created automatically");
            TestSupport.Assert(PlaylistStore.WriteMarker(dir) && PlaylistStore.HasMarker(dir), "marker write/check");
        }
        finally { TestSupport.DeleteDir(root); }
        Console.WriteLine("ok playlist directory isolation");
    }

    static void PlaylistMigrationTests()
    {
        string root = TestSupport.NewTempDir("playlist-migration");
        try
        {
            // 真实旧数据可能还是 version 1（只有 name / tracks，没有 hashes / entries）。
            string v1File = Path.Combine(root, "legacy-v1.json");
            Dictionary<string, object> v1Playlist = new Dictionary<string, object>();
            v1Playlist["name"] = "V1 empty";
            v1Playlist["tracks"] = new List<object>();
            Dictionary<string, object> v1Root = new Dictionary<string, object>();
            v1Root["version"] = 1;
            v1Root["playlists"] = new List<object> { v1Playlist };
            File.WriteAllText(v1File, Json.Encode(v1Root), new UTF8Encoding(false));
            List<PlaylistDef> v1List;
            TestSupport.Assert(PlaylistStore.TryLoad(v1File, out v1List) && v1List.Count == 1
                && v1List[0].Name == "V1 empty" && v1List[0].Paths.Count == 0,
                "v1 legacy file without hashes/entries loads");
            string v1Target = Path.Combine(root, "v1-lists");
            List<PlaylistDef> v1TargetList = new List<PlaylistDef>();
            string v1Error;
            int v1Migrated = MainForm.ImportLegacyIntoStore(v1Target, v1TargetList, v1List, out v1Error);
            TestSupport.Assert(v1Error.Length == 0 && v1Migrated == 1 && v1TargetList.Count == 1,
                "v1 legacy playlist migrates to an independent file");
            PlaylistStore.PlaylistLoadReport v1Report;
            List<PlaylistDef> v1Loaded = PlaylistStore.LoadDirectory(v1Target, out v1Report);
            TestSupport.Assert(v1Loaded.Count == 1 && v1Loaded[0].Name == "V1 empty" && v1Loaded[0].Paths.Count == 0,
                "migrated v1 playlist loads from directory");

            string legacyFile = Path.Combine(root, "playlists.json");
            string target = Path.Combine(root, "playlists");
            string trackA = Path.Combine(root, "Music", "a.mp3");
            string trackB = Path.Combine(root, "Music", "b.mp3");
            PlaylistDef oldA = new PlaylistDef("Old A");
            oldA.Paths.Add(trackA);
            PlaylistEntry entryA = new PlaylistEntry();
            entryA.Title = "A from legacy";
            oldA.SetEntry(trackA, entryA);
            PlaylistDef oldB = new PlaylistDef("Old B");
            oldB.Paths.Add(trackB);
            List<PlaylistDef> legacyList = new List<PlaylistDef>();
            legacyList.Add(oldA);
            legacyList.Add(oldB);
            TestSupport.Assert(PlaylistStore.Save(legacyFile, legacyList), "legacy combined file saved");
            List<PlaylistDef> readLegacy;
            TestSupport.Assert(PlaylistStore.TryLoad(legacyFile, out readLegacy) && readLegacy.Count == 2,
                "legacy combined file readable");

            List<PlaylistDef> targetList = new List<PlaylistDef>();
            string error;
            int migrated = MainForm.ImportLegacyIntoStore(target, targetList, readLegacy, out error);
            TestSupport.Assert(error.Length == 0 && migrated == 2 && targetList.Count == 2,
                "legacy migration imports both playlists");
            PlaylistStore.PlaylistLoadReport report;
            List<PlaylistDef> loaded = PlaylistStore.LoadDirectory(target, out report);
            TestSupport.Assert(loaded.Count == 2 && loaded[0].Name == "Old A" && loaded[1].Name == "Old B",
                "migrated playlists load as independent files");
            TestSupport.Assert(loaded[0].Entries.Count == 1, "playlist entries survive migration");

            int beforeFiles = Directory.GetFiles(target, "*.json").Length;
            int again = MainForm.ImportLegacyIntoStore(target, targetList, readLegacy, out error);
            TestSupport.Assert(error.Length == 0 && again == 0 && targetList.Count == 2,
                "migration is idempotent by playlist name");
            TestSupport.Assert(Directory.GetFiles(target, "*.json").Length == beforeFiles,
                "rerunning migration creates no duplicate files");

            // 新版里已有同名歌单时以新版为准，旧版只补缺失的歌单
            string target2 = Path.Combine(root, "playlists2");
            string keeper = Path.Combine(root, "Music", "keep.mp3");
            PlaylistDef existing = new PlaylistDef("Old A");
            existing.Paths.Add(keeper);
            List<PlaylistDef> list2 = new List<PlaylistDef>();
            list2.Add(existing);
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(target2, existing, new List<string>(), out error),
                "existing new-format playlist saved");
            int merged = MainForm.ImportLegacyIntoStore(target2, list2, readLegacy, out error);
            TestSupport.Assert(error.Length == 0 && merged == 1 && list2.Count == 2
                && list2[0].Name == "Old A" && list2[0].Paths[0] == keeper
                && list2[1].Name == "Old B",
                "existing playlist wins; only missing legacy playlists are added");
        }
        finally { TestSupport.DeleteDir(root); }
        Console.WriteLine("ok playlist migration");
    }

    static void PlaylistDedupeRuleTests()
    {
        string root = TestSupport.NewTempDir("playlist-dedupe");
        try
        {
            string a = Path.Combine(root, "Music", "a.mp3");
            string b = Path.Combine(root, "Music", "b.mp3");
            string normA = TrackImport.PathKey(a);
            PlaylistDef first = new PlaylistDef("First");
            first.Paths.Add(a);
            PlaylistDef second = new PlaylistDef("Second");
            TestSupport.Assert(first.PathKeySet().Contains(normA), "first playlist indexes its own path");

            string normalized;
            HashSet<string> haveFirst = first.PathKeySet();
            TestSupport.Assert(!Playlist.TryAddUniquePath(haveFirst, a, out normalized),
                "same path is a duplicate inside one playlist");
            HashSet<string> haveSecond = second.PathKeySet();
            TestSupport.Assert(Playlist.TryAddUniquePath(haveSecond, a, out normalized),
                "same path is allowed independently in another playlist");
            second.Paths.Add(normalized);
            TestSupport.Assert(second.PathKeySet().Contains(normA),
                "second playlist now holds the same path independently");

            // 同一歌单内，即使两首歌内容哈希相同，只要路径不同就都允许（按确认的路径规则）
            first.SetHash(a, "same-content-hash");
            first.SetHash(b, "same-content-hash");
            HashSet<string> haveByPath = first.PathKeySet();
            TestSupport.Assert(Playlist.TryAddUniquePath(haveByPath, b, out normalized),
                "different paths are allowed even with identical content hash");
            TestSupport.Assert(haveByPath.Count == 2, "path-only rule keeps two different paths");
            TestSupport.Assert(!Playlist.TryAddUniquePath(haveByPath, a, out normalized),
                "same path is still rejected after another path was added");
            TestSupport.Assert(!Playlist.TryAddUniquePath(haveByPath, a.ToUpperInvariant(), out normalized),
                "path check is case-insensitive inside one playlist");

            string dir = Path.Combine(root, "lists");
            string error;
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(dir, first, new List<string>(), out error),
                "save first playlist with shared path: " + error);
            List<string> reserved = new List<string>();
            reserved.Add(first.FileName);
            TestSupport.Assert(PlaylistStore.SavePlaylistFile(dir, second, reserved, out error),
                "save second playlist with the same path: " + error);
            PlaylistStore.PlaylistLoadReport report;
            List<PlaylistDef> loaded = PlaylistStore.LoadDirectory(dir, out report);
            TestSupport.Assert(loaded.Count == 2 && loaded[0].PathKeySet().Contains(normA)
                && loaded[1].PathKeySet().Contains(normA),
                "both independent playlist files keep the shared track path");
        }
        finally { TestSupport.DeleteDir(root); }
        Console.WriteLine("ok playlist dedupe rule");
    }

    static void TagCacheLyricsTests()
    {
        string dir = TestSupport.NewTempDir("tagcache");
        try
        {
            string audio = Path.Combine(dir, "embedded.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Embedded lyric"));
            TagInfo raw = TagReader.Read(audio);
            TestSupport.Assert(raw.Lyrics.IndexOf("Embedded lyric", StringComparison.Ordinal) >= 0,
                "USLT fixture parses as embedded lyrics");

            Settings s = new Settings();
            s.UseCache = true;
            TagCache cache = new TagCache();
            Track first = Library.MakeTrack(audio);
            Library.FillTags(first, cache, s);
            TestSupport.Assert(first.LyricsKnown && first.Lyrics.IndexOf("Embedded lyric", StringComparison.Ordinal) >= 0,
                "first tag read records lyrics");

            string cacheFile = Path.Combine(dir, "cache.json");
            cache.Save(cacheFile);
            TestSupport.Assert(File.Exists(cacheFile), "cache saved");
            TagCache loaded = TagCache.Load(cacheFile);
            Track second = Library.MakeTrack(audio);
            Library.FillTags(second, loaded, s);
            TestSupport.Assert(second.LyricsKnown && second.Lyrics.IndexOf("Embedded lyric", StringComparison.Ordinal) >= 0,
                "embedded lyrics survive cache save/load");

            // 旧版缓存没有 "ly" 字段：必须被视为未知，触发一次重读，而不是把空歌词当真。
            string legacyFile = Path.Combine(dir, "legacy-cache.json");
            List<object> arr = new List<object>();
            Dictionary<string, object> entry = new Dictionary<string, object>();
            entry["p"] = audio;
            entry["sz"] = second.Size;
            entry["mt"] = Library.ToUnix(File.GetLastWriteTimeUtc(audio));
            entry["t"] = "Legacy";
            entry["ht"] = true; // 没有 "ly"
            arr.Add(entry);
            File.WriteAllText(legacyFile, Json.Encode(arr), new UTF8Encoding(false));
            TagCache legacy = TagCache.Load(legacyFile);
            TagInfo old = legacy.Get(audio, second.Size, File.GetLastWriteTimeUtc(audio));
            TestSupport.Assert(old == null, "legacy cache without lyrics is invalidated");

            // 校验值缓存独立于歌词状态。
            loaded.PutHash(audio, second.Size, File.GetLastWriteTimeUtc(audio), "abc123");
            TestSupport.Assert(loaded.GetHash(audio, second.Size, File.GetLastWriteTimeUtc(audio)) == "abc123",
                "hash cache stores values");

            // 元数据变了：旧标签必须失效，否则 FillTags 会误把旧标签当成新内容。
            long newSize = second.Size + 1;
            DateTime newWrite = File.GetLastWriteTimeUtc(audio).AddHours(1);
            loaded.PutHash(audio, newSize, newWrite, "def456");
            TestSupport.Assert(loaded.Get(audio, newSize, newWrite) == null,
                "PutHash invalidates tags when metadata changes");
            TestSupport.Assert(loaded.GetHash(audio, newSize, newWrite) == "def456",
                "PutHash keeps the new hash");

            TagCache preserveCache = new TagCache();
            TagInfo seeded = new TagInfo();
            seeded.Title = "Seed";
            seeded.Lyrics = "Seed lyrics";
            preserveCache.Put(audio, second.Size, File.GetLastWriteTimeUtc(audio), seeded);
            preserveCache.UpdateHashPreservingTags(audio, newSize, newWrite, "keep123");
            TagInfo kept = preserveCache.Get(audio, newSize, newWrite);
            TestSupport.Assert(kept != null && kept.Title == "Seed" && kept.Lyrics == "Seed lyrics",
                "content-same metadata refresh preserves tags");
            TestSupport.Assert(preserveCache.GetHash(audio, newSize, newWrite) == "keep123",
                "content-same metadata refresh stores the new hash");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("ok tag cache lyrics");
    }

    static void PlaylistBehaviourTests()
    {
        Playlist p = new Playlist();
        for (int i = 0; i < 5; i++)
        {
            Track t = new Track();
            t.Path = "t" + i + ".mp3";
            p.Add(t);
        }
        p.Mode = "sequential";
        p.Current = 0;
        TestSupport.Assert(p.NextIndex(false) == 1, "sequential next");
        p.Current = 4;
        TestSupport.Assert(p.NextIndex(false) == -1, "sequential stops at end");
        TestSupport.Assert(p.PrevIndex() == 3, "sequential previous");

        p.Mode = "repeatAll";
        p.Current = 4;
        TestSupport.Assert(p.NextIndex(false) == 0, "repeat all wraps");
        p.Current = 0;
        TestSupport.Assert(p.PrevIndex() == 4, "repeat all previous wraps");

        p.Mode = "repeatOne";
        p.Current = 2;
        TestSupport.Assert(p.NextIndex(true) == 2, "repeat one auto repeats");
        TestSupport.Assert(p.NextIndex(false) == 3, "repeat one manual next advances");
        TestSupport.Assert(p.PrevIndex() == 2, "repeat one previous repeats current");

        p.Mode = "repeatAll";
        p.StopAfterCurrent = true;
        p.Current = 0;
        TestSupport.Assert(p.NextIndex(true) == -1, "stop after current");
        TestSupport.Assert(p.NextIndex(false) == 1, "manual next ignores stop after current");
        p.StopAfterCurrent = false;

        p.Mode = "shuffle";
        p.HistoryLength = 30;
        p.Current = 0;
        p.ResetHistory();
        int[] chosen = new int[30];
        int last = 0;
        for (int i = 0; i < chosen.Length; i++)
        {
            int n = p.NextIndex(false);
            TestSupport.Assert(n >= 0 && n < 5 && n != last, "shuffle avoids immediate repeat");
            chosen[i] = n;
            last = n;
            p.Current = n;
        }
        TestSupport.Assert(p.PrevIndex() == chosen[chosen.Length - 2], "shuffle previous walks history");

        string dir = TestSupport.NewTempDir("playlist-m3u");
        try
        {
            string fa = Path.Combine(dir, "a.mp3");
            string fb = Path.Combine(dir, "b.mp3");
            string sub = Path.Combine(dir, "folder");
            File.WriteAllBytes(fa, new byte[0]);
            File.WriteAllBytes(fb, new byte[0]);
            Directory.CreateDirectory(sub);
            string listFile = Path.Combine(dir, "list.m3u");
            File.WriteAllText(listFile,
                "#EXTM3U\r\n#EXTINF:1,Artist - A\r\na.mp3\r\n" + fb + "\r\nfolder\r\nmissing.mp3\r\n",
                new UTF8Encoding(false));
            List<string> folders = new List<string>();
            int skipped;
            string error;
            List<string> paths = Playlist.ImportM3U(listFile, folders, out skipped, out error);
            TestSupport.Assert(error.Length == 0, "m3u no error");
            TestSupport.Assert(skipped == 1, "m3u counts missing entry");
            TestSupport.Assert(paths.Count == 2, "m3u resolves files");
            TestSupport.Assert(string.Equals(paths[0], fa, StringComparison.OrdinalIgnoreCase)
                && string.Equals(paths[1], fb, StringComparison.OrdinalIgnoreCase), "m3u paths");
            TestSupport.Assert(folders.Count == 1
                && string.Equals(folders[0], sub, StringComparison.OrdinalIgnoreCase), "m3u folder entry");

            List<Track> tracks = new List<Track>();
            Track ta = new Track();
            ta.Path = fa; ta.Title = "A"; ta.Artist = "Artist"; ta.Duration = 65.2;
            tracks.Add(ta);
            string outFile = Path.Combine(dir, "out.m3u");
            Playlist.ExportM3U(outFile, tracks);
            string exported = File.ReadAllText(outFile, Encoding.UTF8);
            TestSupport.Assert(exported.IndexOf("#EXTM3U", StringComparison.Ordinal) >= 0
                && exported.IndexOf("#EXTINF:65,Artist - A", StringComparison.Ordinal) >= 0
                && exported.IndexOf(fa, StringComparison.Ordinal) >= 0, "m3u export");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("ok playlist behaviour");
    }

    static void TextDecodeTests()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("中文");
        string mojibake = Encoding.GetEncoding(28591).GetString(utf8);
        TestSupport.AssertEquals("中文", TextDecode.Fix(mojibake), "UTF-8 read as Latin-1 is repaired");
        TestSupport.AssertEquals("a b c", TextDecode.Tidy("a   b\t c"), "whitespace tidy");
        Console.WriteLine("ok text decode");
    }
}
