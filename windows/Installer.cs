using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TVBannersManager
{
    /// <summary>Installs the program for the current Windows user (no admin needed) and updates it from GitHub.</summary>
    static class Installer
    {
        public const string AppName = "TV Banners Manager";

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
        public static string InstalledExe => Path.Combine(Dir, "TVBannersManager.exe");
        static string RunningExe => Path.GetFullPath(Application.ExecutablePath);

        public static bool RunningInstalledCopy =>
            string.Equals(RunningExe, Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

        public static Version CurrentVersion => typeof(Installer).Assembly.GetName().Version;

        static Version FileVersionOf(string exe)
        {
            try { return new Version(FileVersionInfo.GetVersionInfo(exe).FileVersion); } catch { return new Version(0, 0); }
        }

        public static void CleanupOld()
        {
            try { foreach (var f in Directory.GetFiles(Path.GetDirectoryName(RunningExe), "*.old")) File.Delete(f); } catch { }
        }

        /// <summary>Copies this exe to the user's Programs folder and adds Desktop + Start menu icons.</summary>
        public static void Install()
        {
            Directory.CreateDirectory(Dir);
            if (File.Exists(InstalledExe))
            {
                string old = InstalledExe + ".old";
                try { if (File.Exists(old)) File.Delete(old); } catch { }
                try { File.Move(InstalledExe, old); } catch { }
            }
            File.Copy(RunningExe, InstalledExe, true);
            Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"));
            Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"));
        }

        static void Shortcut(string lnk)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var st = sc.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { InstalledExe });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Dir });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { InstalledExe + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { AppName });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            catch { }
        }

        /// <summary>
        /// Called at start-up. If this copy is not the installed one, offers to install it.
        /// Returns true when the program should close (because the installed copy was started).
        /// </summary>
        public static bool OfferInstall(IWin32Window owner)
        {
            if (RunningInstalledCopy) return false;
            bool exists = File.Exists(InstalledExe);
            var installedVer = exists ? FileVersionOf(InstalledExe) : new Version(0, 0);
            string question;
            if (!exists)
                question = "Install " + AppName + " on this computer?\n\n" +
                           "It adds an icon to the Desktop and the Start menu, so you can open it any time.\n" +
                           "(No administrator rights needed.)\n\n" +
                           "Yes = install    No = just run it this once";
            else if (CurrentVersion > installedVer)
                question = "A newer version (v" + Short(CurrentVersion) + ") than the one installed on this computer (v" + Short(installedVer) + ").\n\nUpdate the installed program?";
            else
                return false; // already installed, same or newer – just run this copy
            if (MessageBox.Show(owner, question, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            try
            {
                Install();
                Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true, WorkingDirectory = Dir });
                MessageBox.Show(owner, "Installed ✔\n\nFrom now on open \"" + AppName + "\" from the Desktop or the Start menu.\nYou can delete the downloaded file.",
                    AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Could not install: " + ex.Message + "\nThe program will run from here instead.", AppName);
                return false;
            }
        }

        public static string Short(Version v) => v.Major + "." + v.Minor + "." + v.Build;

        /// <summary>Downloads the latest build from GitHub; returns the new version, or null if already up to date.</summary>
        public static async Task<Version> UpdateFromGitHub(string repo)
        {
            string url = "https://github.com/" + repo + "/releases/download/windows-latest/TVBannersManager.exe";
            string tmp = Path.Combine(AppConfig.DataDir, "TVBannersManager.new.exe");
            await Net.DownloadFile(url, tmp);
            var newVer = FileVersionOf(tmp);
            if (newVer <= CurrentVersion) { try { File.Delete(tmp); } catch { } return null; }
            // Windows lets us rename a running exe, so swap the files and restart.
            string old = RunningExe + ".old";
            try { if (File.Exists(old)) File.Delete(old); } catch { }
            File.Move(RunningExe, old);
            File.Move(tmp, RunningExe);
            return newVer;
        }

        public static void Restart()
        {
            Process.Start(new ProcessStartInfo(RunningExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(RunningExe) });
            Application.Exit();
        }
    }
}
