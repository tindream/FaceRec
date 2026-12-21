using System;
using System.Collections.Generic;
using System.IO;

namespace FaceRec.Core
{
    /// <summary>定位并校验 InsightFace 模型文件（det_10g.onnx + w600k_r50.onnx）。</summary>
    public static class ModelPaths
    {
        public const string DetFile = "det_10g.onnx";
        public const string RecFile = "w600k_r50.onnx";
        public const string LivenessFile = "minifasnet_v2.onnx";
        /// <summary>完整文件大小下限（缓冲）：det_10g 约 16.1MB，w600k_r50 约 166.3MB，minifasnet_v2 约 1.66MB</summary>
        public const long DetMinBytes = 16_000_000;
        public const long RecMinBytes = 170_000_000;
        public const long LivenessMinBytes = 1_500_000;

        public static string ResolveModelsDir()
        {
            var candidates = new List<string>();
            void AddWithParents(string start)
            {
                try
                {
                    var dir = new DirectoryInfo(start);
                    for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
                    {
                        candidates.Add(Path.Combine(dir.FullName, "Models"));
                        candidates.Add(Path.Combine(dir.FullName, "FaceRec.Win", "Models"));
                    }
                }
                catch { }
            }

            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Models"));
            AddWithParents(AppContext.BaseDirectory);
            AddWithParents(Environment.CurrentDirectory);
            foreach (var c in candidates)
            {
                if (File.Exists(Path.Combine(c, DetFile)) && File.Exists(Path.Combine(c, RecFile))) return c;
            }
            // 找不到时返回首选目录，ValidateModels 会给出缺哪个文件的提示
            return Path.Combine(AppContext.BaseDirectory, "Models");
        }

        /// <summary>检查两个模型文件都在且不是下载中断的残缺文件。</summary>
        public static void ValidateModels(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                throw new DirectoryNotFoundException("模型目录不存在：" + dir);
            string det = Path.Combine(dir, DetFile);
            string rec = Path.Combine(dir, RecFile);
            if (!File.Exists(det))
                throw new FileNotFoundException("缺少人脸检测模型 det_10g.onnx，应位于：" + dir);
            if (!File.Exists(rec))
                throw new FileNotFoundException("缺少人脸识别模型 w600k_r50.onnx，应位于：" + dir);

            long detLen = new FileInfo(det).Length;
            if (detLen < DetMinBytes)
                throw new InvalidDataException($"det_10g.onnx 文件不完整（{detLen / 1048576.0:F1} MB，应约 16.1 MB），请重新下载。");
            long recLen = new FileInfo(rec).Length;
            if (recLen < RecMinBytes)
                throw new InvalidDataException($"w600k_r50.onnx 文件不完整（{recLen / 1048576.0:F1} MB，应约 166.3 MB），请重新下载。");
        }
    }
}
