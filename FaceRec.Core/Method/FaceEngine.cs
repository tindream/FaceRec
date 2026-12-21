using Microsoft.ML.OnnxRuntime;
using System;
using System.Drawing;
using System.IO;

namespace FaceRec.Core
{
    /// <summary>
    /// InsightFace 人脸引擎：SCRFD 检测（det_10g）+ ArcFace 特征（w600k_r50），
    /// 即 buffalo_l 里的检测与识别两段。注册与识别必须共用同一个引擎、同一套特征维度。
    /// </summary>
    public sealed class FaceEngine : IDisposable
    {
        public ScrfdDetector Detector { get; private set; }
        public ArcFaceEmbedder Embedder { get; private set; }
        /// <summary>静默活体检测（minifasnet_v2.onnx）；模型缺失/加载失败时为 null，原因见 LivenessError</summary>
        public LivenessDetector Liveness { get; private set; }
        public string LivenessError { get; private set; }
        public string ModelsDir { get; }
        /// <summary>实际启用的设备：真用上了 DirectML 才是 true</summary>
        public bool IsGpu { get; private set; }
        public string DeviceText => IsGpu ? "GPU (DirectML)" : "CPU";
        /// <summary>勾了 GPU 但退回 CPU 时的原因（没勾或成功则为 null）</summary>
        public string GpuFallbackReason { get; private set; }

        private SessionOptions options;
        private SessionOptions livenessOptions;

        public FaceEngine(string modelsDir, bool useGpu = false)
        {
            ModelsDir = modelsDir;
            ModelPaths.ValidateModels(modelsDir);
            string detPath = Path.Combine(modelsDir, ModelPaths.DetFile);
            string recPath = Path.Combine(modelsDir, ModelPaths.RecFile);

            SessionOptions so = CreateOptions();
            bool gpuActive = false;
            string gpuError = null;
            if (useGpu)
            {
                var gpuOptions = CreateOptions();
                try
                {
                    gpuOptions.AppendExecutionProvider_DML(0);
                    so.Dispose();
                    so = gpuOptions;
                    gpuActive = true;
                }
                catch (Exception ex)
                {
                    gpuOptions.Dispose();
                    gpuError = ex.Message;
                }
            }

            try
            {
                options = so;
                Detector = new ScrfdDetector(detPath, options);
                Embedder = new ArcFaceEmbedder(recPath, options);
                LoadLiveness(modelsDir);
                IsGpu = gpuActive;
                GpuFallbackReason = gpuError;
            }
            catch (Exception ex) when (gpuActive)
            {
                // DirectML 建会话失败（驱动/显卡不支持等）：退回 CPU 再试一次
                Dispose();
                options = CreateOptions();
                Detector = new ScrfdDetector(detPath, options);
                Embedder = new ArcFaceEmbedder(recPath, options);
                LoadLiveness(modelsDir);
                IsGpu = false;
                GpuFallbackReason = "DirectML 初始化失败，已退回 CPU：" + ex.Message;
            }
        }

        /// <summary>
        /// 活体模型是可选增强：缺失/损坏不影响检测与识别，只记录原因。
        /// 固定用 CPU 会话：80×80 小模型 CPU 约 5 ms/张，走 DirectML 首帧要编译 10 秒且稳态还更慢。
        /// </summary>
        private void LoadLiveness(string modelsDir)
        {
            string path = Path.Combine(modelsDir, ModelPaths.LivenessFile);
            if (!File.Exists(path))
            {
                Liveness = null;
                LivenessError = "缺少活体模型 " + ModelPaths.LivenessFile + "，应位于：" + modelsDir;
                return;
            }
            long len = new FileInfo(path).Length;
            if (len < ModelPaths.LivenessMinBytes)
            {
                Liveness = null;
                LivenessError = $"{ModelPaths.LivenessFile} 文件不完整（{len / 1024.0:F0} KB，应约 1.66 MB），请重新下载。";
                return;
            }
            var cpuOptions = CreateOptions();
            try
            {
                Liveness = new LivenessDetector(path, cpuOptions);
                LivenessError = null;
                livenessOptions?.Dispose();
                livenessOptions = cpuOptions;
            }
            catch (Exception ex)
            {
                cpuOptions.Dispose();
                Liveness = null;
                LivenessError = "活体模型加载失败：" + ex.Message;
            }
        }

        private static SessionOptions CreateOptions()
        {
            var so = new SessionOptions();
            so.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            so.IntraOpNumThreads = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
            so.InterOpNumThreads = 1;
            return so;
        }

        /// <summary>检测一张图里的全部人脸</summary>
        public FaceDetectResult Detect(Bitmap bitmap)
        {
            if (Detector == null) throw new ObjectDisposedException(nameof(FaceEngine));
            return Detector.Detect(bitmap);
        }

        /// <summary>用检测框的 5 点关键点对齐并提取 512 维归一化特征</summary>
        public float[] Extract(Bitmap bitmap, FaceBox face, out double elapsedMs)
        {
            if (Embedder == null) throw new ObjectDisposedException(nameof(FaceEngine));
            if (face == null) throw new ArgumentNullException(nameof(face));
            return Embedder.Extract(bitmap, face.Landmarks, out elapsedMs);
        }

        /// <summary>对齐后的 112×112 缩略图（Bitmap 24bpp，调用方负责释放）</summary>
        public Bitmap AlignFace(Bitmap bitmap, FaceBox face, int size = ArcFaceEmbedder.ImageSize)
        {
            if (face == null) throw new ArgumentNullException(nameof(face));
            return ArcFaceEmbedder.CreateThumb(bitmap, face.Landmarks, size);
        }

        /// <summary>静默活体：单张人脸是真实人脸还是打印/屏幕翻拍。失败抛异常（模型未加载时抛中文原因）。</summary>
        public LivenessResult EvaluateLiveness(Bitmap bitmap, FaceBox face, out double elapsedMs)
        {
            if (Liveness == null) throw new InvalidOperationException(LivenessError ?? "活体模型未加载");
            return Liveness.Evaluate(bitmap, face, out elapsedMs);
        }

        public void Dispose()
        {
            Liveness?.Dispose();
            Liveness = null;
            livenessOptions?.Dispose();
            livenessOptions = null;
            Detector?.Dispose();
            Detector = null;
            Embedder?.Dispose();
            Embedder = null;
            options?.Dispose();
            options = null;
        }
    }
}
