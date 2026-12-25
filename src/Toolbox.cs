using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AndroidTool
{
    /// <summary>
    /// 查找 Android 和 Java 工具，统一处理命令参数、输出、超时与取消。
    /// </summary>
    internal static class Toolbox
    {
        private static readonly string[] Sdks = Existing(
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Android\Sdk"));

        private static readonly string[] SearchPath = Existing(
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));

        private static readonly string[] Jdks = Existing(
            Environment.GetEnvironmentVariable("JAVA_HOME"));

        private static string[] Existing(params string[] paths)
        {
            return paths.Where(s => !String.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().Trim('"'))
                .Where(s => Path.IsPathRooted(s) && Directory.Exists(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static IEnumerable<string> BuildTools()
        {
            foreach (string sdk in Sdks)
            {
                string root = Path.Combine(sdk, "build-tools");
                if (!Directory.Exists(root)) continue;
                Version version;
                foreach (string dir in Directory.GetDirectories(root)
                    .Where(d => Version.TryParse(Path.GetFileName(d), out version))
                    .OrderByDescending(d => new Version(Path.GetFileName(d))))
                    yield return dir;
            }
        }

        private static string Locate(string tool)
        {
            bool java = tool == "java" || tool == "keytool";
            var dirs = java ? Jdks.Select(j => Path.Combine(j, "bin")) :
                tool == "adb" ? Sdks.Select(s => Path.Combine(s, "platform-tools")) : BuildTools();
            string name = tool == "apksigner" ? @"lib\apksigner.jar" : tool + ".exe";
            string file = dirs.Concat(SearchPath).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
            if (file != null) return file;
            throw new FileNotFoundException("找不到 " + name + "，请检查 " +
                (java ? "JAVA_HOME 或 PATH。" : "ANDROID_HOME、ANDROID_SDK_ROOT 或 PATH。"));
        }

        internal static string EnvironmentReport()
        {
            var lines = new List<string>();
            foreach (string name in new[] { "adb", "aapt2", "zipalign", "java", "apksigner", "keytool" })
            {
                try { lines.Add(name + "    " + Locate(name)); }
                catch (Exception e) { lines.Add(e.Message); }
            }
            lines.Add("文件摘要和体积分析无需安装 Android SDK。修改环境变量后请重新打开程序。");
            return String.Join("\r\n\r\n", lines);
        }

        // 工具和参数均不经过 cmd，避免路径中的空格、括号或 & 被解释为命令。
        private static string Quote(string arg)
        {
            if (arg.Contains("\"") || arg.EndsWith("\\"))
                throw new ArgumentException("路径或命令参数格式错误。");
            return "\"" + arg + "\"";
        }

        internal static string Run(string tool, CancellationToken token, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            string exe = Locate(tool);
            var parameters = new List<string>();
            if (tool == "apksigner")
            {
                parameters.AddRange(new[] { "-Dfile.encoding=UTF-8", "-jar", exe });
                exe = Locate("java");
            }
            if (tool == "keytool") parameters.Add("-J-Dfile.encoding=UTF-8");
            parameters.AddRange(args);
            int seconds = tool != "adb" ? 90 :
                args.Contains("install") ? 300 : args.Contains("pull") ? 120 : 15;
            var start = new ProcessStartInfo(exe, String.Join(" ", parameters.Select(Quote))) {
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            using (var process = Process.Start(start))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                var watch = Stopwatch.StartNew();
                while (!process.WaitForExit(100))
                {
                    if (!token.IsCancellationRequested && watch.Elapsed.TotalSeconds < seconds) continue;
                    try { process.Kill(); process.WaitForExit(2000); }
                    catch (InvalidOperationException) { }
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException(tool + " 执行超时，请检查文件或设备状态。");
                }
                token.ThrowIfCancellationRequested();
                if (!Task.WaitAll(new Task[] { stdout, stderr }, 5000, token))
                    throw new TimeoutException(tool + " 读取输出超时。");
                string result = (stdout.Result + "\n" + stderr.Result).Trim();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(tool + " 执行失败（退出码 " + process.ExitCode + "）。\n" + result);
                return result;
            }
        }
    }
}
