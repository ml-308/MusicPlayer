using System;
using System.IO;
using System.Text;
using MusicPlayer;

internal static class TestSupport
{
    public static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion failed: " + message);
    }

    public static void AssertEquals(string expected, string actual, string message)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new Exception("Assertion failed: " + message + " (expected '" + expected + "', got '" + actual + "')");
    }

    public static string NewTempDir(string label)
    {
        string dir = Path.Combine(Path.GetTempPath(), "MusicPlayerTests", label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteDir(string dir)
    {
        try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch { }
    }

    public static void WriteAscii(byte[] buffer, int offset, string text)
    {
        for (int i = 0; i < text.Length; i++) buffer[offset + i] = (byte)text[i];
    }

    public static void WriteBe32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)((value >> 24) & 0xff);
        buffer[offset + 1] = (byte)((value >> 16) & 0xff);
        buffer[offset + 2] = (byte)((value >> 8) & 0xff);
        buffer[offset + 3] = (byte)(value & 0xff);
    }

    public static void WriteSyncSafe32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)((value >> 21) & 0x7f);
        buffer[offset + 1] = (byte)((value >> 14) & 0x7f);
        buffer[offset + 2] = (byte)((value >> 7) & 0x7f);
        buffer[offset + 3] = (byte)(value & 0x7f);
    }

    // 最小可用 MP3：仅带一个 ID3v2.3 USLT 帧（不包含实际音频帧）。
    // 用于验证 TagReader 的内嵌歌词解析、TagCache 持久化与按需回退。
    public static byte[] BuildMp3WithUslt(string lyrics)
    {
        byte[] text = Encoding.ASCII.GetBytes(lyrics);
        byte[] payload = new byte[5 + text.Length];
        payload[0] = 0; // Latin-1
        payload[1] = (byte)'e'; payload[2] = (byte)'n'; payload[3] = (byte)'g';
        payload[4] = 0; // 空描述
        Array.Copy(text, 0, payload, 5, text.Length);

        byte[] frame = new byte[10 + payload.Length];
        WriteAscii(frame, 0, "USLT");
        WriteBe32(frame, 4, payload.Length);
        Array.Copy(payload, 0, frame, 10, payload.Length);

        byte[] tag = new byte[10 + frame.Length];
        WriteAscii(tag, 0, "ID3");
        tag[3] = 3; // ID3v2.3
        tag[4] = 0;
        tag[5] = 0;
        WriteSyncSafe32(tag, 6, frame.Length);
        Array.Copy(frame, 0, tag, 10, frame.Length);
        return tag;
    }
}
