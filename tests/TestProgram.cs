using System;

internal static class TestProgram
{
    [STAThread]
    static int Main(string[] args)
    {
        int failed = 0;
        RunSuite("playback-recovery", PlaybackRecoveryTests.Run, ref failed);
        RunSuite("core", CoreTests.Run, ref failed);
        RunSuite("lyrics", LyricsTests.Run, ref failed);
        RunSuite("rescan", RescanTests.Run, ref failed);
        RunSuite("update", UpdateTests.Run, ref failed);
        if (failed == 0)
        {
            Console.WriteLine("ALL TEST SUITES PASSED");
            return 0;
        }
        Console.WriteLine(failed + " TEST SUITE(S) FAILED");
        return 1;
    }

    static void RunSuite(string name, Action test, ref int failed)
    {
        Console.WriteLine("=== " + name + " ===");
        try { test(); }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL [" + name + "] " + ex.Message);
            Console.WriteLine(ex.ToString());
        }
    }
}
