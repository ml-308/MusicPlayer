using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace MusicPlayer
{
    public partial class MainForm
    {
        bool CanImport()
        {
            if (!scanning && !restorePending) return true;
            SetStatus("曲库正在读取，请等当前操作完成。");
            return false;
        }

        void StartScan()
        {
            if (!CanImport() || settings.Folders.Count == 0) return;
            ImportMusic(new List<string>(settings.Folders), "扫描文件夹", true);
        }

        // extraUnavailable：调用方已经判定为不可导入的条目数（例如 m3u 里指向不存在路径的行）。
        // extraNote：追加到结果提示后的补充说明（例如展开了几个文件夹、播放列表读取失败原因）。
        void ImportMusic(List<string> inputs, string action, bool folderScan, bool? includeSubfolders = null, int extraUnavailable = 0, string extraNote = "")
        {
            if (!CanImport()) return;
            if (extraNote == null) extraNote = "";
            if (inputs.Count == 0)
            {
                string empty = "未找到可导入的歌曲。";
                if (extraUnavailable > 0) empty += string.Format("（{0} 项无法读取或不支持）", extraUnavailable);
                if (extraNote.Length > 0) empty += " · " + extraNote;
                SetStatus(empty);
                return;
            }
            scanning = true;
            SetStatus("正在" + action + "…", TimeSpan.Zero);
            UpdateEmptyState();
            var snapshot = new List<Track>(allTracks);
            TagCache tagCache = settings.UseCache ? cache : null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var accepted = new List<Track>();
                int skipped = 0, unavailable = extraUnavailable;
                string error = "";
                try
                {
                    var index = new TrackImport(snapshot);
                    var files = new List<string>();
                    foreach (string input in inputs)
                    {
                        string path = TrackImport.PathKey(input);
                        if (Directory.Exists(path))
                            files.AddRange(Library.CollectFiles(new List<string> { path }, settings, null, null, includeSubfolders));
                        else if (File.Exists(path) && TagReader.IsAudio(path, settings.Extensions)) files.Add(path);
                        else unavailable++;
                    }
                    foreach (string path in files)
                    {
                        Track track = Library.MakeTrack(path);
                        if (!index.TryAdd(track)) { skipped++; continue; }
                        Library.FillTags(track, tagCache, settings);
                        accepted.Add(track);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        scanning = false;
                        int added = 0, refreshed = 0;
                        var existing = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
                        foreach (Track track in allTracks) existing[track.Path] = track;
                        foreach (Track track in accepted)
                        {
                            Track previous;
                            if (!existing.TryGetValue(track.Path, out previous))
                            {
                                allTracks.Add(track);
                                existing.Add(track.Path, track);
                                added++;
                            }
                            else if (previous.IsOffline)
                            {
                                CopyTrackTags(previous, track);
                                previous.IsOffline = false;
                                refreshed++;
                            }
                            else skipped++;
                        }
                        libraryDirty |= added > 0 || refreshed > 0;
                        ApplyFilter();
                        string status = string.Format("{0}完成 · 新增 {1} 首", action, added);
                        if (skipped > 0) status += string.Format(" · 跳过重复 {0} 首", skipped);
                        if (refreshed > 0) status += string.Format(" · 恢复可用 {0} 首", refreshed);
                        if (unavailable > 0) status += string.Format(" · 无法读取或不支持 {0} 项", unavailable);
                        if (extraNote.Length > 0) status += " · " + extraNote;
                        if (error.Length > 0) status += " · " + error;
                        SetStatus(status, TimeSpan.FromSeconds(8));
                        if (SaveLibraryNow() && folderScan && error.Length == 0 && unavailable == 0 && settings.DataVersion < CurrentDataVersion)
                        {
                            settings.DataVersion = CurrentDataVersion;
                            settings.Save(configPath);
                        }
                    });
                }
                catch (InvalidOperationException) { }
            });
        }
    }
}
