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
    /// <summary>
    /// InsightFace ArcFace 特征提取（w600k_r50.onnx，buffalo_l 的识别模型，ResNet50，512 维）。
    /// <para>与 insightface/utils/face_align.py 的 norm_crop 一致：5 点 Umeyama 相似变换对齐到 112×112；
    /// 输入 RGB、(x-127.5)/127.5；输出 512 维特征做 L2 归一化，之后直接点积即余弦相似度。</para>
    /// </summary>
    public sealed class ArcFaceEmbedder : IDisposable
    {
        public const int ImageSize = 112;
        public const int EmbeddingDim = 512;
        /// <summary>ArcFace 标准 5 点模板：左眼、右眼、鼻尖、左嘴角、右嘴角</summary>
        private static readonly double[] DstTemplate =
        {
            38.2946, 51.6963,
            73.5318, 51.5014,
            56.0252, 71.7366,
            41.5493, 92.3655,
            70.7299, 92.2041,
        };

        private readonly InferenceSession session;
        private readonly string inputName;
        private readonly string[] outputNames;

        public ArcFaceEmbedder(string modelPath, SessionOptions options)
        {
            session = new InferenceSession(modelPath, options);
            inputName = session.InputMetadata.Keys.First();
            outputNames = session.OutputMetadata.Keys.ToArray();
        }

        /// <summary>用检测到的 5 个关键点对齐并提特征；返回已 L2 归一化的 512 维向量。</summary>
        public float[] Extract(Bitmap bitmap, PointF[] landmarks, out double elapsedMs)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            if (landmarks == null || landmarks.Length < 5)
                throw new ArgumentException("需要 5 点关键点才能对齐人脸", nameof(landmarks));
            var sw = Stopwatch.StartNew();
            using (var aligned = Align(bitmap, landmarks, ImageSize))
            using (var rgb = new Mat())
            {
                Cv2.CvtColor(aligned, rgb, ColorConversionCodes.BGR2RGB);
                const int plane = ImageSize * ImageSize;
                var buffer = new float[3 * plane];
                unsafe
                {
                    byte* p = (byte*)rgb.DataPointer;
                    for (int i = 0; i < plane; i++)
                    {
                        buffer[i] = (p[i * 3 + 0] - 127.5f) / 127.5f;
                        buffer[plane + i] = (p[i * 3 + 1] - 127.5f) / 127.5f;
                        buffer[2 * plane + i] = (p[i * 3 + 2] - 127.5f) / 127.5f;
                    }
                }
                var input = new DenseTensor<float>(buffer.AsMemory(), new[] { 1, 3, ImageSize, ImageSize });
                using var outputs = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) }, outputNames);
                var tensor = outputs[0].AsTensor<float>();
                if (tensor.Length != EmbeddingDim)
                    throw new InvalidOperationException($"w600k_r50.onnx 输出维度应为 {EmbeddingDim}，实际 {tensor.Length}。");
                var emb = new float[EmbeddingDim];
                double norm = 0;
                for (int i = 0; i < EmbeddingDim; i++)
                {
                    float v = tensor[0, i];
                    emb[i] = v;
                    norm += v * (double)v;
                }
                norm = Math.Sqrt(norm);
                if (norm > 1e-10)
                {
                    float inv = (float)(1.0 / norm);
                    for (int i = 0; i < EmbeddingDim; i++) emb[i] *= inv;
                }
                elapsedMs = sw.Elapsed.TotalMilliseconds;
                return emb;
            }
        }

        /// <summary>
        /// 5 点相似变换（Umeyama，无反射）把关键点对齐到 ArcFace 模板，再 warpAffine 到 size×size。
        /// 返回 BGR 的 Mat（OpenCV 通道顺序），调用方负责释放。
        /// </summary>
        public static Mat Align(Bitmap bitmap, PointF[] landmarks, int size = ImageSize)
        {
            var m = EstimateNorm(landmarks, size);
            using var src = FaceImage.ToBgrMat(bitmap);
            using var affine = new Mat(2, 3, MatType.CV_64FC1);
            affine.Set(0, 0, m[0]);
            affine.Set(0, 1, m[1]);
            affine.Set(0, 2, m[2]);
            affine.Set(1, 0, m[3]);
            affine.Set(1, 1, m[4]);
            affine.Set(1, 2, m[5]);
            var dst = new Mat();
            Cv2.WarpAffine(src, dst, affine, new OpenCvSharp.Size(size, size), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
            return dst;
        }

        /// <summary>
        /// 估计 5 点 → ArcFace 模板的相似变换矩阵 [a, -b, tx, b, a, ty]（与 skimage SimilarityTransform.estimate 一致）。
        /// </summary>
        public static double[] EstimateNorm(PointF[] src, int size = ImageSize)
        {
            if (src == null || src.Length < 5) throw new ArgumentException("需要 5 点关键点", nameof(src));
            double ratio = size / 112.0;
            Span<double> dst = stackalloc double[10];
            for (int i = 0; i < 5; i++)
            {
                dst[i * 2] = DstTemplate[i * 2] * ratio;
                dst[i * 2 + 1] = DstTemplate[i * 2 + 1] * ratio;
            }
            double sx = 0, sy = 0, dx = 0, dy = 0;
            for (int i = 0; i < 5; i++)
            {
                sx += src[i].X; sy += src[i].Y;
                dx += dst[i * 2]; dy += dst[i * 2 + 1];
            }
            sx /= 5; sy /= 5; dx /= 5; dy /= 5;

            double numA = 0, numB = 0, den = 0;
            for (int i = 0; i < 5; i++)
            {
                double px = src[i].X - sx, py = src[i].Y - sy;
                double qx = dst[i * 2] - dx, qy = dst[i * 2 + 1] - dy;
                numA += px * qx + py * qy;
                numB += px * qy - py * qx;
                den += px * px + py * py;
            }
            double a = den > 1e-12 ? numA / den : 1.0;
            double b = den > 1e-12 ? numB / den : 0.0;
            double tx = dx - (a * sx - b * sy);
            double ty = dy - (b * sx + a * sy);
            return new[] { a, -b, tx, b, a, ty };
        }

        /// <summary>输出对齐后的 112×112 人脸缩略图（Bitmap 24bpp，调用方负责释放），用于底库列表展示。</summary>
        public static Bitmap CreateThumb(Bitmap bitmap, PointF[] landmarks, int size = ImageSize)
        {
            using var aligned = Align(bitmap, landmarks, size);
            return OpenCvSharp.Extensions.BitmapConverter.ToBitmap(aligned);
        }

        public void Dispose()
        {
            session.Dispose();
        }
    }
}
