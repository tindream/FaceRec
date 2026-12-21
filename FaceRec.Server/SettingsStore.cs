using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FaceRec.Server
{
    /// <summary>
    /// settings.ini 读写：键名与命令行参数一致（--port=8089），启动时先读文件再用命令行覆盖。
    /// 参考 ScreenShare.Core/SettingsStore。
    /// </summary>
    public sealed class SettingsStore
    {
        private readonly string _path;
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private SettingsStore(string path)
        {
            _path = path;
        }

        public string Path => _path;

        /// <summary>可执行文件目录下的 settings.ini。</summary>
        public static string DefaultPath => System.IO.Path.Combine(AppContext.BaseDirectory, "settings.ini");

        public static SettingsStore Load(string path)
        {
            var store = new SettingsStore(path);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return store;
            try
            {
                foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    var idx = line.IndexOf('=');
                    if (idx > 0) store.Set(line.Substring(0, idx).Trim(), line.Substring(idx + 1).Trim());
                    else store.Set(line, string.Empty);
                }
            }
            catch
            {
                // 文件损坏按默认值启动；界面上重新保存即可覆盖
            }
            return store;
        }

        public void Set(string flag, string value)
        {
            if (!_values.ContainsKey(flag)) _order.Add(flag);
            _values[flag] = value == null ? string.Empty : value;
        }

        public string Get(string flag, string fallback)
        {
            return _values.TryGetValue(flag, out var value) ? value : fallback;
        }

        public IEnumerable<string> Flags => _order;

        public bool Contains(string flag) => _values.ContainsKey(flag);

        public string[] ToArguments()
        {
            var list = new List<string>();
            foreach (var flag in _order)
            {
                var value = _values[flag];
                list.Add(flag);
                if (!string.IsNullOrEmpty(value)) list.Add(value);
            }
            return list.ToArray();
        }

        /// <summary>设置项参数在前、命令行参数在后（后者覆盖前者，Arg 取第一个匹配，所以按"后者优先"重排）。</summary>
        public static string[] Merge(string[] fromSettings, string[] fromCommandLine)
        {
            // Arg() 返回第一个命中的开关，因此命令行必须排在前面才能覆盖 settings.ini
            var settings = fromSettings ?? new string[0];
            var commandLine = fromCommandLine ?? new string[0];
            var merged = new string[commandLine.Length + settings.Length];
            commandLine.CopyTo(merged, 0);
            settings.CopyTo(merged, commandLine.Length);
            return merged;
        }

        public static SettingsStore FromArguments(string path, string[] args)
        {
            var store = new SettingsStore(path);
            if (args == null) return store;
            for (var i = 0; i < args.Length; i++)
            {
                var flag = args[i];
                if (string.IsNullOrEmpty(flag) || !flag.StartsWith("--", StringComparison.Ordinal)) continue;
                var next = i + 1 < args.Length ? args[i + 1] : null;
                if (next != null && !next.StartsWith("--", StringComparison.Ordinal))
                {
                    store.Set(flag, next);
                    i++;
                }
                else store.Set(flag, string.Empty);
            }
            return store;
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# FaceRec.Server 设置（界面保存；键名与命令行参数一致，重启后生效）");
            sb.AppendLine("# 删除本文件即恢复默认值；命令行参数优先于本文件");
            foreach (var flag in _order)
            {
                var value = _values[flag];
                sb.AppendLine(value.Length == 0 ? flag : flag + "=" + value);
            }
            var dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(_path)) File.Delete(_path);
            File.Move(tmp, _path);
        }
    }
}
