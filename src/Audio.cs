using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace MusicPlayer
{
    public enum PlayState { Stopped, Playing, Paused }

    public interface IAudioBackend : IDisposable
    {
        string Name { get; }
        bool Loaded { get; }
        bool HasEnded { get; }
        long PositionMs { get; set; }
        long DurationMs { get; }
        int Volume { get; set; }
        PlayState State { get; }
        string LastError { get; }
        void Load(string path);
        void Play();
        void Pause();
        void Stop();
        void Unload();
    }

    // ================= Windows 媒体引擎（Media Foundation / WinRT）=================
    public class WinRtBackend : IAudioBackend
    {
        sealed class MediaNotifications
        {
            public volatile bool Opened, Ended, Failed;
            public string Error = "";
        }

        MediaPlayer player;
        MediaNotifications notifications;
        bool loaded, opening, wantsPlayback;
        long startPosition, lastReportedPosition;
        int volume = 100;
        readonly System.Diagnostics.Stopwatch openTimer = new System.Diagnostics.Stopwatch();

        public string Name { get { return "Windows 媒体引擎"; } }
        public bool Loaded { get { return loaded; } }
        public string LastError { get { return notifications == null ? "" : notifications.Error; } }
        public bool HasEnded { get { return !opening && notifications != null && notifications.Ended && !Failed; } }
        public bool Failed { get { return notifications != null && notifications.Failed; } }
        internal long PlaybackPositionForFallback { get { return opening ? startPosition : PositionMs; } }
        internal bool IsOpening { get { return opening; } }

        public void Load(string path)
        {
            Load(path, 0, true);
        }

        public void Load(string path, long position, bool autoStart)
        {
            Unload();
            // Every file gets its own player, so late events from a previous file are ignored.
            var next = new MediaPlayer { AutoPlay = false, Volume = volume / 100.0 };
            var events = new MediaNotifications();
            next.MediaOpened += delegate { events.Opened = true; };
            next.MediaEnded += delegate { events.Ended = true; };
            next.MediaFailed += delegate(MediaPlayer sender, MediaPlayerFailedEventArgs args)
            {
                events.Error = args.Error.ToString() + (string.IsNullOrEmpty(args.ErrorMessage) ? "" : " - " + args.ErrorMessage);
                events.Failed = true;
            };
            notifications = events;
            player = next;
            loaded = opening = true;
            wantsPlayback = autoStart;
            startPosition = Math.Max(0, position);
            lastReportedPosition = 0;
            openTimer.Restart();
            try
            {
                player.Source = MediaSource.CreateFromUri(new Uri(path));
            }
            catch
            {
                Unload();
                throw;
            }
        }

        // 等当前音频完成打开后，再定位并开始播放。
        internal bool TickOpening()
        {
            if (!loaded || !opening || Failed) return false;
            try
            {
                if (notifications.Opened)
                {
                    opening = false;
                    if (startPosition > 0) PositionMs = DurationMs > 0 && startPosition >= DurationMs ? 0 : startPosition;
                    if (wantsPlayback) player.Play();
                    return true;
                }
                if (openTimer.ElapsedMilliseconds >= 8000) throw new TimeoutException("打开音频超时");
            }
            catch (Exception ex)
            {
                notifications.Error = ex.Message;
                notifications.Failed = true;
            }
            return false;
        }

        public void Play()
        {
            if (!loaded) return;
            wantsPlayback = true;
            notifications.Ended = false;
            if (!opening) player.Play();
        }

        public void Pause()
        {
            wantsPlayback = false;
            if (loaded && !opening) { try { player.Pause(); } catch { } }
        }

        public void Stop()
        {
            Pause();
            startPosition = 0;
            if (loaded && !opening) PositionMs = 0;
        }

        public void Unload()
        {
            MediaPlayer old = player;
            player = null;
            loaded = opening = false;
            notifications = null;
            if (old != null) { try { old.Dispose(); } catch { } }
        }

        public long PositionMs
        {
            get
            {
                if (!loaded) return 0;
                try { lastReportedPosition = (long)player.PlaybackSession.Position.TotalMilliseconds; } catch { }
                return lastReportedPosition;
            }
            set
            {
                if (opening) { startPosition = Math.Max(0, value); return; }
                try { player.PlaybackSession.Position = TimeSpan.FromMilliseconds(Math.Max(0, value)); } catch { }
            }
        }

        public long DurationMs
        {
            get
            {
                try
                {
                    double ms = player.PlaybackSession.NaturalDuration.TotalMilliseconds;
                    return ms > 0 && !double.IsInfinity(ms) ? (long)ms : 0;
                }
                catch { return 0; }
            }
        }

        public int Volume
        {
            get { return volume; }
            set
            {
                volume = Settings.Clamp(value, 0, 100);
                if (player != null) { try { player.Volume = volume / 100.0; } catch { } }
            }
        }

        public PlayState State
        {
            get
            {
                if (!loaded) return PlayState.Stopped;
                if (opening) return wantsPlayback ? PlayState.Playing : PlayState.Paused;
                if (Failed) return PlayState.Stopped;
                try
                {
                    MediaPlaybackState state = player.PlaybackSession.PlaybackState;
                    if (state == MediaPlaybackState.Playing ||
                        (wantsPlayback && state == MediaPlaybackState.Buffering)) return PlayState.Playing;
                    if (state == MediaPlaybackState.Paused) return PlayState.Paused;
                }
                catch { }
                return PlayState.Stopped;
            }
        }

        public void Dispose() { Unload(); }
    }

    // ================= MCI（winmm，兼容后备）=================
    public class MciBackend : IAudioBackend
    {
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern uint mciSendString(string cmd, StringBuilder ret, uint len, IntPtr hwnd);
        [DllImport("winmm.dll")]
        static extern bool mciGetErrorString(uint err, StringBuilder buf, uint len);

        static int counter = 0;
        string alias;
        bool loaded, volOk = true, ended, userStopped, playedOnce;
        long durationMs, positionHint, lastReportedPosition;
        int volume = 100;
        string err = "";

        public MciBackend()
        {
            counter++;
            alias = "mpmci" + counter.ToString();
        }

        public string Name { get { return "MCI 音频接口"; } }
        public bool Loaded { get { return loaded; } }
        public string LastError { get { return err; } }
        public bool VolumeUnsupported { get { return !volOk; } }

        static string Cmd(string cmd)
        {
            StringBuilder sb = new StringBuilder(700);
            uint e = mciSendString(cmd, sb, 700, IntPtr.Zero);
            if (e != 0)
            {
                StringBuilder eb = new StringBuilder(300);
                mciGetErrorString(e, eb, 300);
                return null;
            }
            return sb.ToString();
        }

        static string CmdOut(string cmd)
        {
            StringBuilder sb = new StringBuilder(700);
            uint e = mciSendString(cmd, sb, 700, IntPtr.Zero);
            if (e != 0) return null;
            return sb.ToString();
        }

        public void Load(string path)
        {
            Unload();
            ended = false; userStopped = false; playedOnce = false; err = "";
            durationMs = positionHint = lastReportedPosition = 0;
            string p = path.Replace('/', '\\');
            string ext = Path.GetExtension(p).ToLowerInvariant();
            string[] types;
            if (ext == ".wav" || ext == ".aif" || ext == ".aiff") types = new string[] { "waveaudio", "mpegvideo", "digitalvideo", null };
            else types = new string[] { "mpegvideo", "digitalvideo", "waveaudio", null };

            foreach (string t in types)
            {
                string cmd = "open \"" + p + "\" alias " + alias;
                if (t != null) cmd = "open \"" + p + "\" type " + t + " alias " + alias;
                if (Cmd(cmd) != null)
                {
                    if (Cmd("set " + alias + " time format milliseconds") == null)
                    {
                        Cmd("close " + alias);
                        continue;
                    }
                    loaded = true;
                    RefreshDuration();
                    return;
                }
                Cmd("close " + alias);
            }
            err = "MCI 无法打开此格式";
        }

        public void Play()
        {
            if (!loaded) return;
            if (State == PlayState.Paused && Cmd("resume " + alias) != null)
            {
                ended = userStopped = false;
                playedOnce = true;
                return;
            }
            if (positionHint > 0 && Cmd("seek " + alias + " to " + positionHint.ToString(CultureInfo.InvariantCulture)) == null)
                throw new InvalidOperationException("MCI 无法定位到播放位置");
            if (Cmd("play " + alias) == null) throw new InvalidOperationException("MCI 无法开始播放");
            ended = userStopped = false;
            playedOnce = true;
        }

        public void Pause()
        {
            if (!loaded) return;
            Cmd("pause " + alias);
            positionHint = PositionMs;
        }

        public void Stop()
        {
            if (!loaded) return;
            userStopped = true;
            Cmd("stop " + alias);
            Cmd("seek " + alias + " to start");
            positionHint = lastReportedPosition = 0;
        }

        public void Unload()
        {
            if (loaded) Cmd("close " + alias);
            loaded = false;
        }

        public long PositionMs
        {
            get
            {
                if (!loaded) return 0;
                string s = CmdOut("status " + alias + " position");
                long value;
                if (s == null || !long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 0)
                    return lastReportedPosition;
                lastReportedPosition = value;
                return value;
            }
            set
            {
                if (!loaded) return;
                long v = Math.Max(0, durationMs > 0 ? Math.Min(durationMs, value) : value);
                bool resume = State == PlayState.Playing;
                if (Cmd("seek " + alias + " to " + v.ToString(CultureInfo.InvariantCulture)) == null) return;
                positionHint = lastReportedPosition = v;
                // MCI 的 seek 会停止当前播放，拖动进度条后恢复播放。
                if (resume && (durationMs <= 0 || v < durationMs)) Cmd("play " + alias);
            }
        }

        public long DurationMs
        {
            get
            {
                if (!loaded) return 0;
                if (durationMs <= 0) RefreshDuration();
                return durationMs;
            }
        }

        void RefreshDuration()
        {
            string length = CmdOut("status " + alias + " length");
            long value;
            if (length != null && long.TryParse(length, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0)
                durationMs = value;
        }

        public int Volume
        {
            get { return volume; }
            set
            {
                volume = Settings.Clamp(value, 0, 100);
                if (!loaded) return;
                string r = Cmd("setaudio " + alias + " volume to " + (volume * 10).ToString());
                if (r == null) volOk = false;
            }
        }

        public PlayState State
        {
            get
            {
                if (!loaded) return PlayState.Stopped;
                string m = CmdOut("status " + alias + " mode");
                if (m == null) return PlayState.Stopped;
                m = m.Trim();
                if (m == "playing") return PlayState.Playing;
                if (m == "paused") return PlayState.Paused;
                return PlayState.Stopped;
            }
        }

        public bool HasEnded
        {
            get
            {
                if (!loaded || ended || userStopped || !playedOnce) return false;
                string mode = CmdOut("status " + alias + " mode");
                if (mode != null && mode.Trim() == "stopped" && durationMs > 0)
                {
                    long previous = lastReportedPosition;
                    long position = Math.Max(PositionMs, previous);
                    long tolerance = Math.Min(400, durationMs / 4);
                    if (position > 0 && position >= durationMs - tolerance) { ended = true; return true; }
                }
                return false;
            }
        }

        public void Dispose()
        {
            Unload();
        }
    }

    // ================= 播放引擎（自动选择后端 + 自动回退）=================
    public class AudioEngine : IDisposable
    {
        public event Action<string> TrackOpened;
        public event Action TrackEnded;
        public event Action<string> TrackFailed;
        public event Action StateChanged;

        const long StallTimeoutMs = 4000;
        const long RecoveryPauseMs = 250;
        readonly Settings settings;
        readonly Func<string, IAudioBackend> createBackend;
        readonly Func<long> now;
        IAudioBackend active;
        string currentPath = "";
        string backendKind = "";
        string lastError = "";
        bool wantsPlayback, endRaised, fallbackTried, retried;
        long lastPosition, lastAdvanceAt, seekSettlesAt, resumeRecoveryAt;
        int volume;

        public AudioEngine(Settings settings)
            : this(settings, CreateNativeBackend, () => (long)(System.Diagnostics.Stopwatch.GetTimestamp() * (1000.0 / System.Diagnostics.Stopwatch.Frequency))) { }

        internal AudioEngine(Settings settings, Func<string, IAudioBackend> createBackend, Func<long> clock)
        {
            this.settings = settings;
            this.createBackend = createBackend;
            now = clock;
            volume = settings.Volume;
        }

        static IAudioBackend CreateNativeBackend(string name)
        {
            if (name == "mci") return new MciBackend();
            return new WinRtBackend();
        }

        public string CurrentPath { get { return currentPath; } }
        public string BackendName { get { return active == null ? "" : active.Name; } }
        public bool HasTrack { get { return active != null && active.Loaded; } }
        public long DurationMs { get { return active == null ? 0 : active.DurationMs; } }
        public string LastError { get { return lastError; } }
        public PlayState State
        {
            get
            {
                if (!HasTrack || endRaised) return PlayState.Stopped;
                return wantsPlayback ? PlayState.Playing : PlayState.Paused;
            }
        }

        public int Volume
        {
            get { return volume; }
            set
            {
                volume = Settings.Clamp(value, 0, 100);
                if (active != null) active.Volume = volume;
            }
        }

        public long PositionMs
        {
            get { return active == null ? 0 : active.PositionMs; }
            set
            {
                if (active == null) return;
                active.PositionMs = value;
                long retry = resumeRecoveryAt;
                ResetProgressCheck();
                resumeRecoveryAt = retry;
                // WinRT may publish the requested position asynchronously. Ignore the seek jump.
                if (active is WinRtBackend) seekSettlesAt = lastAdvanceAt + 750;
            }
        }

        public bool PlayTrack(string path, long startMs)
        {
            return PlayTrack(path, startMs, true);
        }

        public bool PlayTrack(string path, long startMs, bool autoStart)
        {
            if (string.IsNullOrEmpty(path)) return false;
            ReleaseBackend();
            currentPath = path;
            wantsPlayback = autoStart;
            endRaised = fallbackTried = false;
            lastError = "";
            string preferred = settings.Engine == "mci" ? "mci" : "winrt";
            if (TryOpen(preferred, startMs)) return true;
            if (TryFallback(preferred, startMs)) return true;
            ReportFailure();
            return false;
        }

        bool TryOpen(string kind, long position)
        {
            try
            {
                active = createBackend(kind);
                backendKind = kind;
                WinRtBackend win = active as WinRtBackend;
                if (win != null)
                {
                    win.Volume = volume;
                    win.Load(currentPath, position, wantsPlayback);
                }
                else
                {
                    active.Load(currentPath);
                    if (!active.Loaded) throw new InvalidOperationException(active.LastError);
                    active.Volume = volume;
                    if (position > 0) active.PositionMs = position;
                    if (wantsPlayback) active.Play();
                }
                ResetProgressCheck();
            }
            catch (Exception error)
            {
                lastError = error.Message;
                ReleaseBackend();
                return false;
            }
            if (!(active is WinRtBackend)) RaiseTrackOpened();
            RaiseState();
            return true;
        }

        void ResetProgressCheck()
        {
            lastPosition = PositionMs;
            lastAdvanceAt = now();
            seekSettlesAt = 0;
            resumeRecoveryAt = 0;
            retried = false;
        }

        public void Play()
        {
            if (!HasTrack || wantsPlayback) return;
            wantsPlayback = true;
            endRaised = false;
            ResetProgressCheck();
            try { active.Play(); }
            catch (Exception error) { RecoverOrFail(error.Message, lastPosition); return; }
            RaiseState();
        }

        public void Pause()
        {
            if (active == null) return;
            wantsPlayback = false;
            resumeRecoveryAt = 0;
            active.Pause();
            RaiseState();
        }

        public void Toggle()
        {
            if (wantsPlayback) Pause(); else Play();
        }

        public void Stop()
        {
            wantsPlayback = false;
            resumeRecoveryAt = 0;
            endRaised = true;
            if (active != null) active.Stop();
            RaiseState();
        }

        public void Unload()
        {
            ReleaseBackend();
            wantsPlayback = false;
            currentPath = "";
            RaiseState();
        }

        public void Tick()
        {
            if (active == null) return;
            WinRtBackend win = active as WinRtBackend;
            if (win != null)
            {
                bool opened = win.TickOpening();
                if (win.Failed)
                {
                    RecoverOrFail(win.LastError, win.IsOpening ? win.PlaybackPositionForFallback : Math.Max(lastPosition, win.PositionMs));
                    return;
                }
                if (win.IsOpening) return;
                if (opened)
                {
                    ResetProgressCheck();
                    RaiseTrackOpened();
                    RaiseState();
                }
            }
            if (!wantsPlayback || active == null) return;
            long elapsed = now();
            if (resumeRecoveryAt != 0)
            {
                if (elapsed < resumeRecoveryAt) return;
                resumeRecoveryAt = 0;
                lastAdvanceAt = elapsed;
                try { active.Play(); }
                catch (Exception error) { RecoverOrFail(error.Message, lastPosition); }
                return;
            }
            if (active.HasEnded && !endRaised)
            {
                endRaised = true;
                wantsPlayback = false;
                RaiseState();
                if (TrackEnded != null) TrackEnded();
                return;
            }

            long position = PositionMs;
            if (seekSettlesAt != 0)
            {
                if (elapsed < seekSettlesAt) return;
                seekSettlesAt = 0;
                lastPosition = position;
                lastAdvanceAt = elapsed;
                return;
            }
            if (position > lastPosition + 25)
            {
                lastPosition = position;
                lastAdvanceAt = elapsed;
                retried = false;
                return;
            }
            if (elapsed - lastAdvanceAt < StallTimeoutMs) return;
            if (retried)
            {
                RecoverOrFail("播放位置长时间未推进", lastPosition);
                return;
            }
            retried = true;
            // Give the device time to process Pause before issuing Play on the next tick.
            resumeRecoveryAt = elapsed + RecoveryPauseMs;
            try { active.Pause(); }
            catch (Exception error) { RecoverOrFail(error.Message, lastPosition); }
        }

        bool TryFallback(string previous, long position)
        {
            if (fallbackTried) return false;
            fallbackTried = true;
            return TryOpen(previous == "mci" ? "winrt" : "mci", position);
        }

        void RecoverOrFail(string reason, long position)
        {
            string previous = backendKind;
            ReleaseBackend();
            lastError = reason;
            if (!TryFallback(previous, position)) ReportFailure();
        }

        void ReportFailure()
        {
            wantsPlayback = false;
            RaiseState();
            if (TrackFailed != null) TrackFailed("无法播放：" + Path.GetFileName(currentPath) + "（" + lastError + "）");
        }

        void RaiseTrackOpened()
        {
            if (TrackOpened != null) TrackOpened(currentPath);
        }

        void RaiseState()
        {
            if (StateChanged != null) StateChanged();
        }

        void ReleaseBackend()
        {
            if (active == null) return;
            active.Dispose();
            active = null;
        }

        public void Dispose() { ReleaseBackend(); }
    }
}