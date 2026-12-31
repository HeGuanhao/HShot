using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Threading;

namespace HShot
{
    internal sealed class Release
    {
        public Version Version;
        public string Digest;
        public long Size;
        public byte[] Package;
        public string Url { get { return Updates.Releases + "/download/v" + Version + "/HShot.exe"; } }
    }

    // Use only this repository's stable release and its GitHub-provided asset digest.
    // Release notes and server-supplied URLs are never executed or used as file paths.
    internal sealed class Updates
    {
        internal const string Releases = "https://github.com/HeGuanhao/HShot/releases";
        private const string Api = "https://api.github.com/repos/HeGuanhao/HShot/releases/latest";
        private const int Limit = 32 * 1024 * 1024;
        public static readonly Version Current = new Version(typeof(App).Assembly.GetName().Version.ToString(3));
        public Release Pending { get; private set; }
        private CancellationTokenSource request;

        private static object Field(Dictionary<string, object> item, string key)
        {
            object value;
            return item != null && item.TryGetValue(key, out value) ? value : null;
        }

        internal static Release Parse(string json, Version current)
        {
            var meta = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 24 }
                .DeserializeObject(json) as Dictionary<string, object>;
            if (!Object.Equals(Field(meta, "draft"), false) || !Object.Equals(Field(meta, "prerelease"), false)) return null;
            var tag = Field(meta, "tag_name") as string;
            if (tag == null || !Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")) return null;
            var version = new Version(tag.Substring(1));
            if (version <= current || "v" + version != tag) return null;
            var assets = Field(meta, "assets") as IEnumerable;
            if (assets != null)
            {
                foreach (var item in assets)
                {
                    var asset = item as Dictionary<string, object>;
                    if (!Object.Equals(Field(asset, "name"), "HShot.exe") ||
                        !Object.Equals(Field(asset, "state"), "uploaded")) continue;
                    var digest = Field(asset, "digest") as string;
                    var size = Convert.ToInt64(Field(asset, "size"), CultureInfo.InvariantCulture);
                    if (size < 1024 || size > Limit || digest == null ||
                        !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                        throw new InvalidDataException("新版缺少有效的 GitHub 文件校验值或尺寸异常，已停止更新。");
                    var release = new Release { Version = version, Size = size, Digest = digest.Substring(7) };
                    if (!String.Equals(Field(asset, "browser_download_url") as string, release.Url, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("发布地址与 HShot 官方仓库不符。");
                    return release;
                }
            }
            throw new InvalidDataException("新版还没有提供 HShot.exe，请稍后重试。");
        }

        internal static bool Allowed(Uri uri)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || uri.UserInfo.Length != 0)
                return false;
            switch (uri.Host.ToLowerInvariant())
            {
                case "api.github.com":
                case "github.com":
                case "release-assets.githubusercontent.com":
                case "objects.githubusercontent.com":
                case "github-releases.githubusercontent.com":
                    return true;
                default: return false;
            }
        }

        private static async Task<byte[]> Fetch(string url, long limit, CancellationToken cancel)
        {
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("HShot/" + Current);
                var uri = new Uri(url);
                for (int i = 0; i < 5 && Allowed(uri); i++)
                {
                    using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && response.Headers.Location != null)
                        {
                            uri = new Uri(uri, response.Headers.Location);
                            continue;
                        }
                        if (response.StatusCode == HttpStatusCode.NotFound && url == Api) return null;
                        response.EnsureSuccessStatusCode();
                        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载超出预期大小。");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new MemoryStream())
                        using (cancel.Register(() => stream.Dispose()))
                        {
                            byte[] chunk = new byte[32768];
                            int n;
                            while ((n = await stream.ReadAsync(chunk, 0, chunk.Length, cancel).ConfigureAwait(false)) != 0)
                            {
                                if (output.Length + n > limit) throw new InvalidDataException("下载超出预期大小。");
                                output.Write(chunk, 0, n);
                            }
                            return output.ToArray();
                        }
                    }
                }
                throw new InvalidDataException("下载地址无效，已停止更新。");
            }
        }

        internal static void Verify(Release release, Stream stream)
        {
            if (stream.Length != release.Size || release.Size > Limit) throw new InvalidDataException("新版程序下载不完整。");
            using (var sha = SHA256.Create())
            {
                var digest = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!String.Equals(digest, release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("新版程序的 SHA-256 校验失败，已保留现有程序。");
            }
        }

        public async Task<Release> Download(Version installed = null)
        {
            if (Pending != null) return Pending;
            if (request != null) throw new InvalidOperationException("正在检查更新，请稍候。");
            using (request = new CancellationTokenSource(TimeSpan.FromSeconds(75)))
            {
                try
                {
                    var json = await Fetch(Api, 1024 * 1024, request.Token);
                    if (json == null) return null;
                    var release = Parse(Encoding.UTF8.GetString(json), installed ?? Current);
                    if (release == null) return null;
                    release.Package = await Fetch(release.Url, release.Size, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    using (var stream = new MemoryStream(release.Package)) Verify(release, stream);
                    Pending = release;
                    return release;
                }
                finally { request = null; }
            }
        }

        public void Cancel()
        {
            if (request != null) request.Cancel();
            Pending = null;
        }

        internal static bool Matches(string file, Version version)
        {
            var id = AssemblyName.GetAssemblyName(file);
            return id.Name == "HShot" && id.Version.Revision == 0 && id.Version.ToString(3) == version.ToString() &&
                id.ProcessorArchitecture == ProcessorArchitecture.Amd64;
        }

        internal static void Apply(Release release, string target, Version installed)
        {
            if (release.Version <= installed) throw new InvalidOperationException("不能回退到旧版本。");
            string backup = target + ".previous";
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(release.Package, 0, release.Package.Length);
                    fs.Flush(true);
                }
                using (var fs = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    Verify(release, fs);
                    if (!Matches(temp, release.Version)) throw new InvalidDataException("下载的程序版本或平台与发布信息不符。");
                    if (File.Exists(backup))
                    {
                        if (AssemblyName.GetAssemblyName(backup).Name != "HShot")
                            throw new IOException("备份路径已有其他文件。");
                        File.Delete(backup);
                    }
                    // Windows allows renaming a running executable on the same volume.
                    File.Move(target, backup);
                    try { File.Move(temp, target); }
                    catch { File.Move(backup, target); throw; }
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed partial class Editor
    {
        private DispatcherTimer updateTimer;
        private bool checking, restart;
        private void ScheduleUpdates()
        {
            if (updateTimer != null) updateTimer.Stop();
            if (!settings.Updates) { updates.Cancel(); return; }
            updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(18) };
            updateTimer.Tick += async delegate
            {
                updateTimer.Interval = TimeSpan.FromHours(12);
                await CheckUpdates(false);
            };
            updateTimer.Start();
        }

        private async Task CheckUpdates(bool manual)
        {
            if (checking || exiting || (manual && (busy || Window.OwnedWindows.Count != 0))) return;
            checking = true;
            try
            {
                if (manual) { ShowMain(); Status("正在检查 GitHub 正式版…"); }
                var release = await updates.Download();
                if (tray == null || exiting || (!manual && !settings.Updates)) return;
                if (release == null)
                {
                    if (manual)
                    {
                        Status("当前已是最新正式版 v" + Updates.Current);
                        MessageBox.Show(Window, "当前已是最新正式版 v" + Updates.Current + "。", "HShot · 检查更新");
                    }
                    return;
                }
                if (updateTimer != null) updateTimer.Stop();
                Status("新版 v" + release.Version + " 已校验，退出时更新。");
                if (manual && !busy && Window.OwnedWindows.Count == 0) CheckReady();
                else Notify("新版已就绪", "v" + release.Version + " 将在退出时更新。点此可立即重启。");
            }
            catch (Exception error)
            {
                if (manual && tray != null && !exiting)
                {
                    Status("更新检查未完成，仍可正常截图。");
                    MessageBox.Show("检查更新未完成，请稍后重试。\n" + error.Message, "HShot · 更新");
                }
            }
            finally { checking = false; }
        }

        private void CheckReady()
        {
            if (updates.Pending == null || busy || exiting || Window.OwnedWindows.Count > 0) return;
            var reply = MessageBox.Show(Window, "v" + updates.Pending.Version +
                " 已下载，SHA-256 校验通过。\n\n是  ·  现在更新并重启\n否  ·  退出 HShot 时更新\n取消  ·  放弃这次更新",
                "HShot · 新版就绪", MessageBoxButton.YesNoCancel, MessageBoxImage.Information, MessageBoxResult.No);
            if (reply == MessageBoxResult.Cancel)
            {
                updates.Cancel();
                Status("已放弃本次更新。");
                if (settings.Updates) { ScheduleUpdates(); updateTimer.Interval = TimeSpan.FromHours(12); }
            }
            if (reply != MessageBoxResult.Yes) return;
            restart = true;
            ExitDesktop();
            if (!exiting) restart = false;
        }

        private void FinishUpdates()
        {
            if (updateTimer != null) updateTimer.Stop();
            var pending = updates.Pending;
            updates.Cancel();
            if (pending == null) return;
            try
            {
                Updates.Apply(pending, typeof(App).Assembly.Location, Updates.Current);
                App.Restart = restart;
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法替换 HShot，旧版已保留。请将程序放到可写目录，或从 GitHub 手动下载。\n" +
                    ex.Message + "\n" + Updates.Releases, "HShot · 更新未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
