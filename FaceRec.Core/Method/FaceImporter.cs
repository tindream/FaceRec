using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;

namespace FaceRec.Core
{
    /// <summary>批量导入的单张图片结果。</summary>
    public sealed class FaceImportItem
    {
        public string Type { get; set; }
        public string File { get; set; }
        public string Name { get; set; }
        /// <summary>added / appended / failed</summary>
        public string Status { get; set; }
        public int PersonId { get; set; }
        public int FaceCount { get; set; }
        public string Note { get; set; }
    }

    public sealed class FaceImportReport
    {
        public string Root { get; set; }
        public string GalleryFolder { get; set; }
        public DateTime StartedLocal { get; set; }
        public DateTime FinishedLocal { get; set; }
        public int TotalFiles { get; set; }
        public int AddedPersons { get; set; }
        public int AppendedSamples { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public SortedDictionary<string, int> TypePersons { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public SortedDictionary<string, int> TypeSamples { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
        public List<FaceImportItem> Failures { get; } = new List<FaceImportItem>();
        public List<FaceImportItem> All { get; } = new List<FaceImportItem>();
    }

    /// <summary>
    /// 按目录批量注册：一级子文件夹名作为人员类型，图片文件名（去扩展名）作为姓名。
    /// <para>同类型下同名人员的多张图片追加为多条样脸；每张图取面积最大的人脸（不做活体，证照/翻拍图直接用）。</para>
    /// </summary>
    public static class FaceImporter
    {
        private static readonly string[] Exts = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff" };

        public static FaceImportReport Import(string root, FaceGallery gallery, FaceEngine engine,
            Action<string> log = null, Action<int, int> progress = null)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                throw new DirectoryNotFoundException("图片根目录不存在：" + root);
            if (gallery == null) throw new ArgumentNullException(nameof(gallery));
            if (engine == null) throw new ArgumentNullException(nameof(engine));

            var report = new FaceImportReport
            {
                Root = Path.GetFullPath(root),
                GalleryFolder = gallery.Folder,
                StartedLocal = DateTime.Now,
            };

            // 一级子文件夹：文件夹名 = 人员类型
            var folders = Directory.GetDirectories(report.Root)
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .Select(d => new
                {
                    Type = Path.GetFileName(d),
                    Files = Directory.GetFiles(d)
                        .Where(f => Array.IndexOf(Exts, Path.GetExtension(f).ToLowerInvariant()) >= 0)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                })
                .Where(x => x.Files.Count > 0)
                .ToList();

            int total = folders.Sum(f => f.Files.Count);
            report.TotalFiles = total;
            log?.Invoke($"扫描完成：{folders.Count} 个类型文件夹，共 {total} 张图片；目标底库 {gallery.Folder}（现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条）");
            foreach (var f in folders) log?.Invoke($"  [{f.Type}] {f.Files.Count} 张");

            int done = 0;
            var swAll = Stopwatch.StartNew();
            gallery.BeginBatch();
            try
            {
                foreach (var folder in folders)
                {
                    report.TypePersons[folder.Type] = 0;
                    report.TypeSamples[folder.Type] = 0;
                    foreach (var file in folder.Files)
                    {
                        done++;
                        string name = Path.GetFileNameWithoutExtension(file);
                        string relSource = folder.Type + "/" + Path.GetFileName(file);
                        var item = new FaceImportItem { Type = folder.Type, File = file, Name = name };
                        try
                        {
                            // 同一个源文件已注册过：直接跳过（不重复跑检测），重跑整个目录只补新增/之前失败的图
                            var pre = gallery.FindByTypeAndName(folder.Type, name);
                            if (pre != null && string.Equals(pre.Source ?? "", relSource, StringComparison.OrdinalIgnoreCase))
                            {
                                item.Status = "skipped";
                                item.PersonId = pre.Id;
                                item.Note = "已注册过，跳过";
                                report.Skipped++;
                                report.All.Add(item);
                                progress?.Invoke(done, total);
                                continue;
                            }
                            using (var bmp = FaceImage.LoadBitmap(file))
                            {
                                var face = DetectLargest(engine, bmp, out int faceCount, out bool shrunk, out float score);
                                item.FaceCount = faceCount;
                                if (face == null)
                                {
                                    item.Status = "failed";
                                    item.Note = "未检测到人脸";
                                }
                                else
                                {
                                    if (faceCount > 1) item.Note = $"检测到 {faceCount} 张脸，取面积最大者";
                                    if (shrunk) item.Note = (item.Note ?? "") + $"大特写缩小后检出（得分 {score:F2}）";
                                    var emb = engine.Extract(bmp, face, out _);
                                    using (var thumb = engine.AlignFace(bmp, face))
                                    {
                                        var existing = gallery.FindByTypeAndName(folder.Type, name);
                                        if (existing != null)
                                        {
                                            gallery.AddEmbedding(existing, emb, thumb);
                                            item.Status = "appended";
                                            item.PersonId = existing.Id;
                                            report.AppendedSamples++;
                                            report.TypeSamples[folder.Type] = report.TypeSamples.TryGetValue(folder.Type, out int s0) ? s0 + 1 : 1;
                                        }
                                        else
                                        {
                                            var person = gallery.Add(folder.Type, name, emb, relSource, thumb);
                                            item.Status = "added";
                                            item.PersonId = person.Id;
                                            report.AddedPersons++;
                                            report.TypePersons[folder.Type] = report.TypePersons.TryGetValue(folder.Type, out int p0) ? p0 + 1 : 1;
                                            report.TypeSamples[folder.Type] = report.TypeSamples.TryGetValue(folder.Type, out int s1) ? s1 + 1 : 1;
                                        }
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            item.Status = "failed";
                            item.Note = ex.Message;
                        }

                        report.All.Add(item);
                        if (item.Status == "failed")
                        {
                            report.Failed++;
                            report.Failures.Add(item);
                            log?.Invoke($"  [失败] {folder.Type}/{Path.GetFileName(file)}：{item.Note}");
                        }
                        progress?.Invoke(done, total);
                        if (done % 50 == 0 || done == total)
                        {
                            double sec = swAll.Elapsed.TotalSeconds;
                            double rate = done / Math.Max(0.001, sec);
                            log?.Invoke($"进度 {done}/{total}（{done * 100.0 / Math.Max(1, total):F1}%），{rate:F1} 张/秒，已新增 {report.AddedPersons} 人、追加 {report.AppendedSamples} 条、跳过 {report.Skipped} 张、失败 {report.Failed} 张，预计剩余 {(total - done) / Math.Max(0.001, rate) / 60.0:F1} 分钟");
                        }
                    }
                }
            }
            finally
            {
                gallery.EndBatch();
            }

            report.FinishedLocal = DateTime.Now;
            log?.Invoke($"完成：共 {report.TotalFiles} 张，新增 {report.AddedPersons} 人，追加样脸 {report.AppendedSamples} 条，跳过 {report.Skipped} 张，失败 {report.Failed} 张；" +
                        $"底库现有 {gallery.PersonCount} 人 / {gallery.TotalEmbeddings} 条特征，用时 {swAll.Elapsed.TotalSeconds:F1} 秒。");
            return report;
        }

        /// <summary>
        /// 取图中面积最大的人脸。证件照式的大特写（脸占满整幅画面）直接缩放 640 检测会漏检，
        /// 此时把整图缩到 1/2、1/4 放到白色画布中央再检一次，并把坐标换算回原图。
        /// </summary>
        private static FaceBox DetectLargest(FaceEngine engine, Bitmap bmp, out int faceCount, out bool shrunk, out float score)
        {
            shrunk = false;
            score = 0;
            var det = engine.Detect(bmp);
            faceCount = det.Faces == null ? 0 : det.Faces.Count;
            if (faceCount > 0)
            {
                var best = det.Faces.OrderByDescending(x => x.Area).First();
                score = best.Score;
                return best;
            }

            const int maxW = 1600, maxH = 1600;
            foreach (float scale in new[] { 0.5f, 0.25f })
            {
                int w = Math.Max(1, (int)(bmp.Width * scale));
                int h = Math.Max(1, (int)(bmp.Height * scale));
                if (w > maxW || h > maxH) continue;
                int pad = Math.Max(80, Math.Max(w, h) / 8);
                int cw = w + pad * 2, ch = h + pad * 2;
                using (var canvas = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(bmp, pad, pad, w, h);
                    }
                    var det2 = engine.Detect(canvas);
                    int cnt = det2.Faces == null ? 0 : det2.Faces.Count;
                    if (cnt == 0) continue;
                    var c = det2.Faces.OrderByDescending(x => x.Area).First();
                    var mapped = new FaceBox
                    {
                        X1 = (c.X1 - pad) / scale,
                        Y1 = (c.Y1 - pad) / scale,
                        X2 = (c.X2 - pad) / scale,
                        Y2 = (c.Y2 - pad) / scale,
                        Score = c.Score,
                        Landmarks = c.Landmarks == null ? null : c.Landmarks
                            .Select(pt => new PointF((pt.X - pad) / scale, (pt.Y - pad) / scale))
                            .ToArray(),
                    };
                    faceCount = cnt;
                    shrunk = true;
                    score = c.Score;
                    return mapped;
                }
            }
            return null;
        }
    }
}
