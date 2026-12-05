using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MusicPlayer
{
    public partial class MainForm
    {
        const int CurrentDataVersion = 1;
        bool libraryDirty;
        bool libraryReadFailed;
        long resumePosition;
        string pendingLibrarySetting;

        bool SaveState()
        {
            if (!miniMode && WindowState == FormWindowState.Normal)
            {
                settings.WindowW = (int)Math.Round(Width * 96.0 / Sf);
                settings.WindowH = (int)Math.Round(Height * 96.0 / Sf);
                settings.WindowX = Left;
                settings.WindowY = Top;
            }
            settings.SortColumn = sortColumn;
            settings.SortAsc = sortAsc;
            settings.PlayMode = playlist.Mode;
            if (!settings.RememberState)
            {
                settings.LastTrack = "";
                settings.LastPositionMs = 0;
            }
            else if (!restorePending)
            {
                settings.LastTrack = playingTrack == null ? "" : playingTrack.Path;
                settings.LastPositionMs = engine.HasTrack ? engine.PositionMs : resumePosition;
            }
            bool librarySaved = !libraryDirty || SaveLibraryNow();
            bool settingsSaved = settings.Save(configPath);
            if (!scanning && !restorePending && cache != null) cache.Save(cachePath);
            return librarySaved && settingsSaved && !libraryReadFailed;
        }

        bool SaveLibraryNow()
        {
            if (restorePending || libraryReadFailed) return false;
            if (!libraryDirty) return true;
            var entries = new List<LibraryEntry>(allTracks.Count);
            foreach (Track track in allTracks)
            {
                entries.Add(new LibraryEntry(track.Path) { Hash = track.Hash ?? "", Size = track.Size, MTime = track.MTime });
            }
            if (!LibraryStore.Save(settings.ResolveLibraryFile(), entries))
            {
                SetStatus("曲库保存失败，请检查设置中的曲库文件位置。", TimeSpan.FromSeconds(10));
                return false;
            }
            libraryDirty = false;
            return true;
        }

        void RestoreState()
        {
            RestoreLibrary(settings.ResolveLibraryFile(), false);
        }

        void RestoreLibrary(string file, bool switching, string oldSetting = null, bool requestScan = false)
        {
            if (switching)
            {
                pendingLibrarySetting = settings.LibraryFile;
                settings.LibraryFile = oldSetting;
            }
            restorePending = true;
            UpdateEmptyState();
            SetStatus("正在读取曲库…", TimeSpan.Zero);
            bool legacy = !switching && settings.DataVersion < CurrentDataVersion;
            var legacyPaths = !switching ? new List<string>(settings.LastPlaylist) : new List<string>();
            var playlistPaths = new List<string>();
            if (legacy)
                foreach (PlaylistDef definition in settings.Playlists) playlistPaths.AddRange(definition.Paths);
            bool useCache = settings.UseCache;
            // Capture a UI handle before a fast restore can finish on the worker.
            var ui = new WindowsFormsSynchronizationContext();
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<LibraryEntry> entries;
                bool loaded = LibraryStore.TryLoad(file, out entries);
                bool unreadable = !loaded && LibraryStore.Exists(file);
                int originalCount = entries.Count;
                bool recoverFromPlaylists = legacy && !loaded && playlistPaths.Count > 0;
                bool migrate = !switching && ((!loaded && legacyPaths.Count > 0) || recoverFromPlaylists);
                if (!loaded)
                    foreach (string path in legacyPaths) entries.Add(new LibraryEntry(path));
                if (recoverFromPlaylists)
                    foreach (string path in playlistPaths) entries.Add(new LibraryEntry(path));

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tracks = new List<Track>(entries.Count);
                int offline = 0;
                foreach (LibraryEntry entry in entries)
                {
                    string path = TrackImport.PathKey(entry.Path);
                    if (path.Length == 0 || !seen.Add(path)) continue;
                    Track track = Library.MakeTrack(path);
                    track.IsOffline = !File.Exists(path);
                    if (track.IsOffline)
                    {
                        track.Size = entry.Size;
                        track.MTime = entry.MTime;
                        track.Hash = entry.Hash;
                        offline++;
                    }
                    else
                    {
                        Library.FillTags(track, useCache ? cache : null, settings);
                        if (entry.Size == track.Size && entry.MTime > 0 && entry.MTime == track.MTime)
                            track.Hash = entry.Hash;
                    }
                    tracks.Add(track);
                }
                try
                {
                    ui.Post(delegate
                    {
                        if (IsDisposed || Disposing) return;
                        restorePending = false;
                        if (switching)
                        {
                            string selected = pendingLibrarySetting;
                            pendingLibrarySetting = null;
                            if (!loaded)
                            {
                                settings.Save(configPath);
                                UpdateEmptyState();
                                SetStatus("无法读取选中的曲库，已保留原位置。", TimeSpan.FromSeconds(12));
                                return;
                            }
                            settings.LibraryFile = selected;
                        }
                        libraryReadFailed = unreadable;
                        if (switching)
                        {
                            engine.Unload();
                            playingTrack = null;
                            resumePosition = 0;
                            ResetNowPlaying();
                        }
                        allTracks = tracks;
                        ApplyFilter();
                        if (!switching && settings.RememberState)
                        {
                            string last = TrackImport.PathKey(settings.LastTrack);
                            playingTrack = allTracks.Find(t => string.Equals(t.Path, last, StringComparison.OrdinalIgnoreCase));
                            resumePosition = playingTrack == null ? 0 : Math.Max(0, settings.LastPositionMs);
                            SyncPlaylist();
                            if (playingTrack != null)
                            {
                                UpdateNowPlayingUI(playingTrack);
                                if (resumePosition > 0) lblPos.Text = Library.FormatDuration(resumePosition / 1000.0);
                            }
                        }
                        UpdateEmptyState();
                        libraryDirty = migrate && !unreadable;
                        bool migrated = !libraryDirty || SaveLibraryNow();
                        bool recoveryScan = !switching && !unreadable && settings.Folders.Count > 0 && settings.ScanOnStart &&
                            ((!loaded && tracks.Count == 0) || (legacy && (originalCount == 0 || originalCount >= 5000)));
                        if (!unreadable && migrated && (switching || legacy || settings.LastPlaylist.Count > 0))
                        {
                            if (!switching)
                            {
                                settings.LastPlaylist.Clear();
                                if (!recoveryScan) settings.DataVersion = CurrentDataVersion;
                            }
                            settings.Save(configPath);
                        }
                        if (unreadable) SetStatus("无法读取已保存的曲库，请在设置中检查曲库文件位置。", TimeSpan.FromSeconds(12));
                        else if (offline > 0) SetStatus(string.Format("已读取曲库（{0} 首，{1} 首文件暂不可用）", tracks.Count, offline));
                        else if (tracks.Count > 0) SetStatus(string.Format("已读取曲库（{0} 首）", tracks.Count));
                        else SetStatus(DefaultStatus);
                        if (recoveryScan || (switching && requestScan)) StartScan();
                    }, null);
                }
                catch (InvalidOperationException) { }
            });
        }

        void ResetNowPlaying()
        {
            lblTitle.Text = "未在播放";
            lblInfo.Text = "双击歌曲开始播放";
            lblPos.Text = lblDur.Text = "00:00";
            seekBar.Value = 0;
            Text = "轻音播放器  -  Light Music Player";
            coverPathLoaded = "";
            SetCover(null, "");
            SyncLyrics(null);
        }

        public bool PrepareForUpdate(out string error)
        {
            if (restorePending || scanning)
            {
                error = "曲库正在读取或导入，请等操作完成后再更新。";
                return false;
            }
            if (!SaveState())
            {
                error = "无法保存设置或曲库，请先检查存储位置。";
                return false;
            }
            error = "";
            return true;
        }
    }
}
