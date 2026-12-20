using System;
using System.Collections.Generic;
using System.Reflection;
using MusicPlayer;

internal static class PlaybackRecoveryTests
{
    sealed class FakeBackend : IAudioBackend
    {
        public FakeBackend(string name) { Name = name; }
        public string Name { get; private set; }
        public bool Loaded { get; private set; }
        public bool HasEnded { get; set; }
        public long PositionMs { get; set; }
        public long DurationMs { get { return 60000; } }
        public int Volume { get; set; }
        public PlayState State { get; private set; }
        public string LastError { get { return ""; } }
        public int Plays, Pauses;
        public bool FailPlay;
        public void Load(string path) { Loaded = true; }
        public void Play()
        {
            Plays++;
            if (FailPlay) throw new InvalidOperationException("play rejected");
            State = PlayState.Playing;
        }
        public void Pause() { Pauses++; State = PlayState.Paused; }
        public void Stop() { State = PlayState.Stopped; PositionMs = 0; }
        public void Unload() { Loaded = false; }
        public void Dispose() { Unload(); }
    }

    sealed class Scenario : IDisposable
    {
        public readonly List<FakeBackend> Backends = new List<FakeBackend>();
        public readonly AudioEngine Engine;
        public FakeBackend Current { get { return Backends[Backends.Count - 1]; } }
        public int Failures, Ended;
        public long Now;
        public bool FailFirstPlay;

        public Scenario(string preferred)
        {
            var constructor = typeof(AudioEngine).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(Settings), typeof(Func<string, IAudioBackend>), typeof(Func<long>) }, null);
            Func<string, IAudioBackend> make = name =>
            {
                var backend = new FakeBackend(name) { FailPlay = FailFirstPlay && Backends.Count == 0 };
                Backends.Add(backend);
                return backend;
            };
            Func<long> clock = () => Now;
            Engine = (AudioEngine)constructor.Invoke(new object[] { new Settings { Engine = preferred, Volume = 62 }, make, clock });
            Engine.TrackFailed += _ => Failures++;
            Engine.TrackEnded += () => Ended++;
        }

        public void Tick(long milliseconds) { Now += milliseconds; Engine.Tick(); }
        public void Dispose() { Engine.Dispose(); }
    }

    static void Assert(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    public static void Run()
    {
        using (var test = new Scenario("winrt"))
        {
            test.Engine.PlayTrack("initial.wav", 0);
            test.Tick(3999);
            Assert(test.Current.Plays == 1, "opening gets the full time to start");
            test.Tick(1);
            Assert(test.Current.Plays == 1 && test.Current.Pauses == 1, "flat startup first pauses the device");
            test.Tick(249);
            Assert(test.Current.Plays == 1, "recovery allows pause to take effect");
            test.Tick(1);
            Assert(test.Current.Plays == 2, "recovery resumes on a later tick");
            test.Current.PositionMs = 300;
            test.Tick(100);
            test.Current.PositionMs = 2600;
            test.Tick(3900);
            Assert(test.Backends.Count == 1 && test.Current.Plays == 2, "reported progress prevents fallback");
            test.Engine.Pause();
            test.Tick(18000);
            Assert(test.Current.Plays == 2, "user pause disables recovery");
            test.Engine.Play();
            test.Tick(4000);
            test.Tick(250);
            Assert(test.Current.Plays == 4 && test.Current.Pauses == 3, "resume on an already open source is monitored");
            test.Tick(4000);
            Assert(test.Current.Name == "mci" && test.Backends.Count == 2 && test.Current.PositionMs == 2600 &&
                test.Current.Volume == 62 && test.Engine.CurrentPath == "initial.wav", "fallback preserves position, volume, and track");
            test.Tick(4000);
            test.Tick(250);
            test.Tick(4000);
            test.Tick(30000);
            Assert(test.Failures == 1 && test.Ended == 0 && test.Backends.Count == 2 && !test.Engine.HasTrack,
                "persistent position freeze reports one failure without advancing the queue");
        }
        using (var test = new Scenario("mci"))
        {
            test.FailFirstPlay = true;
            Assert(test.Engine.PlayTrack("mci.wav", 900) && test.Current.Name == "winrt" && !test.Backends[0].Loaded,
                "rejected MCI play immediately tries WinRT");
            test.Current.HasEnded = true;
            test.Tick(4000);
            test.Tick(4000);
            Assert(test.Ended == 1 && test.Failures == 0 && test.Current.Plays == 1, "natural end wins and signals once");
            test.Current.HasEnded = false;
            test.Engine.PlayTrack("stop.wav", 0);
            test.Tick(4000);
            test.Engine.Stop();
            test.Tick(20000);
            Assert(test.Current.Plays == 1 && test.Engine.State == PlayState.Stopped, "explicit stop never restarts playback");
        }
        using (var test = new Scenario("mci"))
        {
            test.Engine.PlayTrack("seek.wav", 0, false);
            Assert(test.Current.Volume == 62, "saved volume is applied to an opened compatibility device");
            test.Tick(6000);
            Assert(test.Current.Plays == 0, "loading paused never starts playback");
            test.Engine.Play();
            test.Tick(3000);
            test.Engine.PositionMs = 15000;
            test.Tick(3000);
            Assert(test.Current.Plays == 1, "seek gives the playback clock a new baseline");
            test.Tick(1000);
            test.Tick(250);
            Assert(test.Current.Plays == 2, "recovery measures stalls from the new seek position");
        }
    }
}
