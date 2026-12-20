using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MusicPlayer;

internal static class LyricsTests
{
    public static void Run()
    {
        ParseCases();
        EncodingAndFind();
        EmbeddedFallback();
        Console.WriteLine("PASS lyrics");
    }

    static void ParseCases()
    {
        string lrc = "[ti:Demo]\r\n[offset:500]\r\n[00:01.00]Hello\r\n[00:01.00]你好\r\n"
            + "[00:02.50][00:04.00]Again\r\n[00:03.00]Line3\r\n";
        Lyrics ly = LyricLoader.ParseLrc(lrc);
        TestSupport.Assert(ly.Found && ly.Synced, "lrc parsed as synced");
        TestSupport.Assert(ly.Lines.Count == 4, "translation merged and lines counted");
        TestSupport.Assert(ly.Lines[0].Time == 500 && ly.Lines[0].Text == "Hello" && ly.Lines[0].Trans == "你好",
            "translation merge + offset");
        TestSupport.Assert(ly.Lines[1].Time == 2000 && ly.Lines[1].Text == "Again", "first timestamp of multi-line");
        TestSupport.Assert(ly.Lines[2].Time == 2500 && ly.Lines[2].Text == "Line3", "sorted line");
        TestSupport.Assert(ly.Lines[3].Time == 3500 && ly.Lines[3].Text == "Again", "second timestamp of multi-line");
        TestSupport.Assert(ly.IndexAt(499) == -1 && ly.IndexAt(500) == 0 && ly.IndexAt(2000) == 1 && ly.IndexAt(4000) == 3,
            "timestamp lookup");

        Lyrics plain = LyricLoader.ParseLrc("[ar:Someone]\nJust plain\nsecond");
        TestSupport.Assert(plain.Found && !plain.Synced && plain.Lines.Count == 2, "plain lyrics");
        Lyrics empty = LyricLoader.ParseLrc("");
        TestSupport.Assert(!empty.Found && empty.Lines.Count == 0, "empty lyrics");
        Lyrics word = LyricLoader.ParseLrc("[00:01.00]<00:01.00>Hello <00:02.00>world");
        TestSupport.Assert(word.Found && word.Lines.Count == 1 && word.Lines[0].Text == "Hello world",
            "word tags stripped");
        Console.WriteLine("ok lrc parser");
    }

    static void EncodingAndFind()
    {
        string dir = TestSupport.NewTempDir("lyrics-files");
        try
        {
            string utf8Path = Path.Combine(dir, "utf8.lrc");
            File.WriteAllText(utf8Path, "[00:01.00]中文", new UTF8Encoding(true));
            TestSupport.Assert(LyricLoader.ReadTextSmart(utf8Path).IndexOf("中文", StringComparison.Ordinal) >= 0,
                "utf8 BOM lrc read");
            string utf16Path = Path.Combine(dir, "utf16.lrc");
            File.WriteAllText(utf16Path, "[00:01.00]中文", Encoding.Unicode);
            TestSupport.Assert(LyricLoader.ReadTextSmart(utf16Path).IndexOf("中文", StringComparison.Ordinal) >= 0,
                "utf16 lrc read");

            string audio = Path.Combine(dir, "01 - Song.mp3");
            File.WriteAllBytes(audio, new byte[0]);
            string lrc = Path.Combine(dir, "Song.lrc");
            File.WriteAllText(lrc, "[00:01.00]From lrc", new UTF8Encoding(false));
            LyricLoader.ClearCache();
            LyricLoader.ExtraDirs = new List<string>();
            Lyrics ly = LyricLoader.Load(audio, "", "Song", "Artist");
            TestSupport.Assert(ly.Found && string.Equals(ly.Source, lrc, StringComparison.OrdinalIgnoreCase)
                && ly.Lines.Count == 1 && ly.Lines[0].Text == "From lrc",
                "lrc lookup ignores leading track number");
        }
        finally
        {
            TestSupport.DeleteDir(dir);
            LyricLoader.ClearCache();
            LyricLoader.ExtraDirs = new List<string>();
        }
        Console.WriteLine("ok lrc encoding and lookup");
    }

    static void EmbeddedFallback()
    {
        string dir = TestSupport.NewTempDir("lyrics-embed");
        try
        {
            string audio = Path.Combine(dir, "embed.mp3");
            File.WriteAllBytes(audio, TestSupport.BuildMp3WithUslt("[00:01.00]Embedded lyric"));
            LyricLoader.ClearCache();
            LyricLoader.ExtraDirs = new List<string>();
            Track t = new Track();
            t.Path = audio;
            t.LyricsKnown = false;
            Lyrics first = LyricLoader.ForTrack(t);
            TestSupport.Assert(first.Found && first.Source == "内嵌歌词" && first.Lines.Count == 1
                && first.Lines[0].Text == "Embedded lyric", "embedded lyrics read on demand");
            TestSupport.Assert(t.LyricsKnown && t.Lyrics.IndexOf("Embedded lyric", StringComparison.Ordinal) >= 0,
                "track lyric state updated");

            Lyrics again = LyricLoader.ForTrack(t);
            TestSupport.Assert(again.Found && again.Source == "内嵌歌词", "embedded lyrics cached");

            Track knownEmpty = new Track();
            knownEmpty.Path = Path.Combine(dir, "missing.mp3");
            knownEmpty.LyricsKnown = true;
            LyricLoader.ClearCache();
            Lyrics none = LyricLoader.ForTrack(knownEmpty);
            TestSupport.Assert(!none.Found, "known-empty track has no lyrics");
        }
        finally
        {
            TestSupport.DeleteDir(dir);
            LyricLoader.ClearCache();
            LyricLoader.ExtraDirs = new List<string>();
        }
        Console.WriteLine("ok embedded lyrics fallback");
    }
}
