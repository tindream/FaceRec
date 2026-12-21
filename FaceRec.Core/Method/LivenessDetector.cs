using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;

namespace FaceRec.Core
{
    /// <summary>单张人脸的静默活体结果（3 类概率 + 真实人脸概率）</summary>
    public sealed class LivenessResult
    {
        /// <summary>softmax 后的 3 类概率，顺序与模型输出一致：[0]=打印攻击、[1]=真实人脸、[2]=重放攻击</summary>
        public float[] Probs { get; set; }
        /// <summary>真实人脸概率（LiveClassIndex 对应项）</summary>
        public float LiveScore { get; set; }
        /// <summary>伪造概率 = 1 - LiveScore</summary>
        public float SpoofScore => Math.Max(0f, 1f - LiveScore);
        public double ElapsedMs { get; set; }
        public bool IsLive(float threshold) => LiveScore >= threshold;
    }

    /// <summary>
    /// MiniFASNet-V2（2.7_80x80）静默活体检测：单帧区分真实人脸与打印照片 / 屏幕重放。
    /// <para>与 minivision-ai/Silent-Face-Anti-Spoofing 一致：以检测框中心、2.7 倍最长边裁出方形区域
    /// （超出图片时缩小/平移回图内），缩放到 80×80，BGR 原始 0~255、NCHW；
    /// 输出 3 类 logits，softmax 后取 class 1（真实人脸）概率作为活体分，class 0/2 为打印/重放攻击。</para>
    /// </summary>
    public sealed class LivenessDetector : IDisposable
    {
        public const int InputSize = 80;
        /// <summary>裁剪倍率：对应权重名 2.7_80x80（框中心 2.7 倍边长）</summary>
        public const float CropScale = 2.7f;
        /// <summary>真实人脸在 3 类输出中的下标（MiniFASNet 原实现 label==1 为真实人脸）</summary>
        public const int LiveClassIndex = 1;

        private readonly InferenceSession session;
        private readonly string inputName;
        private readonly string outputName;

        public LivenessDetector(string modelPath, SessionOptions options)
        {
            if (!File.Exists(modelPath)) throw new FileNotFoundException("缺少活体检测模型 minifasnet_v2.onnx", modelPath);
            session = new InferenceSession(modelPath, options);
            inputName = session.InputMetadata.Keys.First();
            outputName = session.OutputMetadata.Keys.First();
            var meta = session.InputMetadata[inputName];
            if (meta.Dimensions.Length != 4 || meta.Dimensions[2] != InputSize || meta.Dimensions[3] != InputSize)
                throw new InvalidOperationException($"minifasnet_v2.onnx 输入尺寸应为 [1,3,{InputSize},{InputSize}]，实际 [{string.Join(",", meta.Dimensions)}]。");
        }

        /// <summary>
        /// 以人脸框中心、scale 倍最长边裁出方形区域并缩放到 size×size（BGR，调用方负责释放）。
        /// 与 Minivision CropImage 一致：裁框超过图片短边时缩小倍率，越出图片边界时整体平移回图内。
        /// </summary>
        public static Mat CropFace(Bitmap bitmap, FaceBox face, int size = InputSize, float scale = CropScale)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            if (face == null) throw new ArgumentNullException(nameof(face));
            using var src = FaceImage.ToBgrMat(bitmap);
            float imgW = bitmap.Width, imgH = bitmap.Height;
            float w = Math.Max(1f, face.Width), h = Math.Max(1f, face.Height);
            float side = Math.Max(8f, scale * Math.Max(w, h));
            float maxSide = Math.Min(imgW, imgH);
            if (side > maxSide) side = maxSide;
            float x0 = face.CenterX - side / 2f;
            float y0 = face.CenterY - side / 2f;
            if (x0 < 0f) x0 = 0f;
            if (y0 < 0f) y0 = 0f;
            if (x0 + side > imgW) x0 = imgW - side;
            if (y0 + side > imgH) y0 = imgH - side;
            double k = size / (double)side;
            using var m = new Mat(2, 3, MatType.CV_64FC1);
            m.Set(0, 0, k); m.Set(0, 1, 0d); m.Set(0, 2, -x0 * k);
            m.Set(1, 0, 0d); m.Set(1, 1, k); m.Set(1, 2, -y0 * k);
            var dst = new Mat();
            Cv2.WarpAffine(src, dst, m, new OpenCvSharp.Size(size, size), InterpolationFlags.Linear, BorderTypes.Replicate);
            return dst;
        }

        /// <summary>评估一张人脸（静默、无需动作/交互）。</summary>
        public LivenessResult Evaluate(Bitmap bitmap, FaceBox face, out double elapsedMs)
        {
            var sw = Stopwatch.StartNew();
            using var crop = CropFace(bitmap, face);
            var probs = RunCrop(crop);
            var r = new LivenessResult { Probs = probs, LiveScore = probs[LiveClassIndex] };
            elapsedMs = sw.Elapsed.TotalMilliseconds;
            r.ElapsedMs = elapsedMs;
            return r;
        }

        public LivenessResult Evaluate(Bitmap bitmap, FaceBox face)
        {
            return Evaluate(bitmap, face, out _);
        }

        private float[] RunCrop(Mat bgr80)
        {
            const int plane = InputSize * InputSize;
            var buffer = new float[3 * plane];
            // 模型吃原始 0~255（BGR，NCHW），不要 /255（上游与 LiteRT 卡一致，除以 255 会全部判成伪造类）
            unsafe
            {
                byte* p = (byte*)bgr80.DataPointer;
                for (int i = 0; i < plane; i++)
                {
                    buffer[i] = p[i * 3 + 0];
                    buffer[plane + i] = p[i * 3 + 1];
                    buffer[2 * plane + i] = p[i * 3 + 2];
                }
            }
            var input = new DenseTensor<float>(buffer.AsMemory(), new[] { 1, 3, InputSize, InputSize });
            using var outputs = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) }, new[] { outputName });
            var t = outputs[0].AsTensor<float>();
            if (t.Length < 3) throw new InvalidDataException($"minifasnet_v2.onnx 输出长度异常：{t.Length}。");
            var logits = new float[3];
            int k = 0;
            foreach (var v in t)
            {
                if (k >= 3) break;
                logits[k++] = v;
            }
            return Softmax3(logits);
        }

        private static float[] Softmax3(float[] logits)
        {
            float max = Math.Max(logits[0], Math.Max(logits[1], logits[2]));
            double e0 = Math.Exp(logits[0] - max);
            double e1 = Math.Exp(logits[1] - max);
            double e2 = Math.Exp(logits[2] - max);
            double sum = e0 + e1 + e2;
            return new[] { (float)(e0 / sum), (float)(e1 / sum), (float)(e2 / sum) };
        }

        // 注：本模型输出头没有内置 softmax（上游 torch 代码里另外做 softmax），这里统一再归一化。

        public void Dispose()
        {
            session.Dispose();
        }
    }
}
