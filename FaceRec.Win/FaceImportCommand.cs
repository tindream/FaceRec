using System;
using System.IO;
using System.Linq;
using System.Text;

using FaceRec.Core;

namespace FaceRec.Win
{
    /// <summary>
    /// 按目录批量注册：FaceRec.Win.exe --import-faces &lt;根目录&gt; [--gallery &lt;底库目录&gt;] [cpu|gpu]
    /// <para>根目录下一级子文件夹名作为人员类型（如 工人 / 学生 / 职工），图片文件名（去扩展名）作为姓名；
    /// 默认写入 exe 所在目录的 Gallery（或指定 --gallery），过程写 import_faces_progress.log，结果写 import_faces_result.txt / .csv。</para>
    /// </summary>
    public static class FaceImportCommand
    {
        public static int Run(string[] args)
        {
            string root = null;
            string galleryDir = null;
            bool gpu = false;
            for (int i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--gallery", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) galleryDir = args[++i];
                }
                else if (a.StartsWith("--gallery=", StringComparison.OrdinalIgnoreCase))
                {
                    galleryDir = a.Substring("--gallery=".Length);
                }
                else if (string.Equals(a, "gpu", StringComparison.OrdinalIgnoreCase))
                {
                    gpu = true;
                }
                else if (!a.StartsWith("--") && root == null)
                {
                    root = a;
                }
            }

            if (string.IsNullOrWhiteSpace(root))
            {
                return 2;
            }

            string outDir = AppContext.BaseDirectory;
            string progressFile = Path.Combine(outDir, "import_faces_progress.log");
            string resultFile = Path.Combine(outDir, "import_faces_result.txt");
            string csvFile = Path.Combine(outDir, "import_faces_report.csv");
            var logLock = new object();

            void Log(string line)
            {
                string text = $"[{DateTime.Now:HH:mm:ss}] {line}";
                lock (logLock)
                {
                    try { File.AppendAllText(progressFile, text + Environment.NewLine, new UTF8Encoding(false)); } catch { }
                }
            }

            try
            {
                SelfTest.DisableBackgroundThrottling();
                try { File.WriteAllText(progressFile, "", new UTF8Encoding(false)); } catch { }
                Log("开始批量注册，根目录：" + root);
                var gallery = new FaceGallery(galleryDir);
                gallery.Load();
                Log($"目标底库：{gallery.Folder}（现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征）");
                string modelsDir = ModelPaths.ResolveModelsDir();
                using (var engine = new FaceEngine(modelsDir, gpu))
                {
                    Log($"模型目录：{modelsDir}；设备：{engine.DeviceText}");
                    var report = FaceImporter.Import(root, gallery, engine, Log, (done, total) => { });
                    WriteReports(resultFile, csvFile, report);
                    Log("结果已写入：" + resultFile);
                    Log("明细已写入：" + csvFile);
                    return 0;
                }
            }
            catch (Exception ex)
            {
                Log("失败：" + ex);
                try { File.WriteAllText(resultFile, "批量注册失败：" + ex + Environment.NewLine, new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        private static void WriteReports(string resultFile, string csvFile, FaceImportReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FaceRec 批量注册结果");
            sb.AppendLine($"根目录：{report.Root}");
            sb.AppendLine($"底库目录：{report.GalleryFolder}");
            sb.AppendLine($"开始：{report.StartedLocal:yyyy-MM-dd HH:mm:ss}  结束：{report.FinishedLocal:yyyy-MM-dd HH:mm:ss}  用时：{(report.FinishedLocal - report.StartedLocal).TotalSeconds:F1} 秒");
            sb.AppendLine($"图片总数：{report.TotalFiles}  新增人员：{report.AddedPersons}  追加样脸：{report.AppendedSamples}  跳过：{report.Skipped}  失败：{report.Failed}");
            sb.AppendLine();
            sb.AppendLine("按类型统计：");
            foreach (var type in report.TypePersons.Keys)
            {
                report.TypePersons.TryGetValue(type, out int persons);
                report.TypeSamples.TryGetValue(type, out int samples);
                sb.AppendLine($"  {type}：{persons} 人 / {samples} 条特征");
            }
            if (report.Failures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("失败明细：");
                foreach (var f in report.Failures)
                    sb.AppendLine($"  [{f.Type}] {Path.GetFileName(f.File)}：{f.Note}");
            }
            File.WriteAllText(resultFile, sb.ToString(), new UTF8Encoding(false));

            var csv = new StringBuilder();
            csv.AppendLine("类型,姓名,源文件,状态,人员编号,检测人脸数,备注");
            foreach (var it in report.All)
            {
                string status = it.Status == "added" ? "新增" : (it.Status == "appended" ? "追加样脸" : (it.Status == "skipped" ? "跳过" : "失败"));
                csv.AppendLine($"{Csv(it.Type)},{Csv(it.Name)},{Csv(it.File)},{status},{it.PersonId},{it.FaceCount},{Csv(it.Note)}");
            }
            File.WriteAllText(csvFile, csv.ToString(), new UTF8Encoding(true));
        }

        private static string Csv(string s)
        {
            s = s ?? "";
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
