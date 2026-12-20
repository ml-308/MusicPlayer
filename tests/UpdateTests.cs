using System;
using System.IO;
using System.Text;
using MusicPlayer;
using UpdateKit;

internal static class UpdateTests
{
    public static void Run()
    {
        string h1 = new string('a', 64);
        string h2 = new string('B', 64);
        string json = "{\"tag_name\":\"v9.9.9\",\"assets\":["
            + "{\"name\":\"MusicPlayer.exe\",\"browser_download_url\":\"https://example.invalid/exe\",\"size\":321,\"digest\":\"sha256:" + h1.ToUpperInvariant() + "\"},"
            + "{\"name\":\"MusicPlayer-Setup-9.9.9.exe\",\"browser_download_url\":\"https://example.invalid/setup\",\"size\":654,\"digest\":\"sha256:" + h2 + "\"}"
            + "]}";
        UpdateInfo info = new UpdateInfo();
        UpdateCheck.ParseAssets(json, info);
        TestSupport.Assert(info.HasPortableExe && info.CanSelfUpdate, "portable update has digest");
        TestSupport.Assert(info.ExeUrl == "https://example.invalid/exe" && info.ExeSize == 321
            && info.ExeSha256 == h1, "exe asset fields");
        TestSupport.Assert(info.SetupUrl == "https://example.invalid/setup" && info.SetupSize == 654
            && info.SetupSha256 == h2.ToLowerInvariant(), "setup asset fields");

        string noDigestJson = "{\"assets\":[{\"name\":\"MusicPlayer.exe\",\"browser_download_url\":\"https://example.invalid/exe\",\"size\":321}]}";
        UpdateInfo noDigest = new UpdateInfo();
        UpdateCheck.ParseAssets(noDigestJson, noDigest);
        TestSupport.Assert(noDigest.HasPortableExe && !noDigest.CanSelfUpdate && noDigest.ExeSha256.Length == 0,
            "portable update without digest is not self-updatable");

        string badDigestJson = "{\"assets\":[{\"name\":\"MusicPlayer.exe\",\"browser_download_url\":\"https://example.invalid/exe\",\"size\":321,\"digest\":\"sha256:xyz\"}]}";
        UpdateInfo badDigest = new UpdateInfo();
        UpdateCheck.ParseAssets(badDigestJson, badDigest);
        TestSupport.Assert(!badDigest.CanSelfUpdate && badDigest.ExeSha256.Length == 0, "invalid digest is ignored");

        string twoCandidates = "{\"assets\":["
            + "{\"name\":\"MusicPlayer.exe\",\"browser_download_url\":\"https://example.invalid/first\",\"size\":100},"
            + "{\"name\":\"MusicPlayer-portable.exe\",\"browser_download_url\":\"https://example.invalid/second\",\"size\":200,\"digest\":\"sha256:" + h1 + "\"}]}";
        UpdateInfo picked = new UpdateInfo();
        UpdateCheck.ParseAssets(twoCandidates, picked);
        TestSupport.Assert(picked.ExeUrl == "https://example.invalid/second" && picked.ExeSize == 200
            && picked.CanSelfUpdate, "asset without digest must not block a later verified candidate");

        TestSupport.Assert(UpdateCheck.NormalizeSha256("sha256:" + h1.ToUpperInvariant()) == h1, "normalize sha256 prefix/case");
        TestSupport.Assert(UpdateCheck.NormalizeSha256("abc") == "" && UpdateCheck.NormalizeSha256(new string('g', 64)) == "",
            "invalid sha256 rejected");
        TestSupport.Assert(UpdateCheck.CompareVersion("2.1.1", "2.1.0") > 0
            && UpdateCheck.CompareVersion(UpdateCheck.Normalize("v2.1.0"), "2.1.0") == 0, "version compare");

        string dir = TestSupport.NewTempDir("update-verify");
        try
        {
            string file = Path.Combine(dir, "update.exe");
            byte[] bytes = Encoding.ASCII.GetBytes("MZ" + "payload for update verification");
            File.WriteAllBytes(file, bytes);
            string hash = Library.Sha256OfFile(file);
            string error;
            TestSupport.Assert(UpdateCheck.VerifyDownloadedUpdate(file, "sha256:" + hash.ToUpperInvariant(), bytes.Length, out error),
                "valid update accepted: " + error);
            TestSupport.Assert(!UpdateCheck.VerifyDownloadedUpdate(file, new string('0', 64), bytes.Length, out error),
                "wrong SHA256 rejected");
            TestSupport.Assert(!UpdateCheck.VerifyDownloadedUpdate(file, hash, bytes.Length + 1, out error),
                "wrong size rejected");
            TestSupport.Assert(!UpdateCheck.VerifyDownloadedUpdate(file, "", bytes.Length, out error),
                "missing SHA256 rejected");
            TestSupport.Assert(!UpdateCheck.VerifyDownloadedUpdate(file + ".missing", hash, bytes.Length, out error),
                "missing file rejected");

            string notExe = Path.Combine(dir, "notexe.bin");
            byte[] notExeBytes = Encoding.ASCII.GetBytes("not an executable");
            File.WriteAllBytes(notExe, notExeBytes);
            string notExeHash = Library.Sha256OfFile(notExe);
            TestSupport.Assert(!UpdateCheck.VerifyDownloadedUpdate(notExe, notExeHash, notExeBytes.Length, out error),
                "non-PE content rejected even with matching hash");
        }
        finally { TestSupport.DeleteDir(dir); }
        Console.WriteLine("PASS update");
    }
}
