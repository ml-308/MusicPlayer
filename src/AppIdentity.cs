using System;
using System.Runtime.InteropServices;

namespace MusicPlayer
{
    // 应用身份（AUMID）：Windows 媒体浮层、任务栏和读取 SMTC 的第三方软件靠它显示应用名。
    // 便携版只在运行时向系统声明身份，不写任何注册表；安装版由安装程序登记同名 AUMID 键。
    static class AppIdentity
    {
        public const string AppUserModelId = "LightMusicPlayer.MusicPlayer";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appID);

        // 必须在创建任何窗口 / COM / WinRT 对象之前调用；任何失败都静默忽略，不影响启动。
        public static void Register()
        {
            try { SetCurrentProcessExplicitAppUserModelID(AppUserModelId); }
            catch { }
        }
    }
}
