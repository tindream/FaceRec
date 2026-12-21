using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;

namespace FaceRec.Core
{
    /// <summary>
    /// InsightFace SCRFD 人脸检测（det_10g.onnx，buffalo_l 的检测模型）。
    /// <para>预处理/解码与 insightface/model_zoo/scrfd.py 一致：等比缩放到最长边 640、左上角对齐补黑边、
    /// RGB、(x-127.5)/128；网络输出 9 个张量——3 个 stride（8/16/32）的得分（已含 Sigmoid）、
    /// 框距离、5 点关键点距离，距离要乘 stride 再按锚点中心解码，每个特征点 2 个锚点。</para>
    /// </summary>
    public sealed class ScrfdDetector : IDisposable
    {
        public const int InputSize = 640;
        /// <summary>每个 stride 的分支数（得分/框/关键点）</summary>
        private const int Fmc = 3;
        private static readonly int[] Strides = { 8, 16, 32 };
        /// <summary>det_10g 带关键点，每个位置 2 个锚点</summary>
        private const int NumAnchors = 2;
        /// <summary>det_10g.onnx 的输出名：3 组得分、3 组框、3 组关键点（已从模型图确认）</summary>
        private static readonly string[] DetOutputNames =
        {
            "448", "471", "494",   // stride 8/16/32 得分（已 Sigmoid）
            "451", "474", "497",   // stride 8/16/32 bbox 距离
            "454", "477", "500",   // stride 8/16/32 5 点关键点距离
        };

        private readonly InferenceSession session;
        private readonly string inputName;
        private readonly string[] outputNames;

        /// <summary>检出阈值（SCRFD 得分已是 0~1 概率，默认 0.5）</summary>
        public float ScoreThreshold { get; set; } = 0.5f;
        /// <summary>NMS 的 IoU 阈值（insightface 默认 0.4）</summary>
        public float NmsThreshold { get; set; } = 0.4f;
        /// <summary>最多返回多少张脸（0 = 不限）</summary>
        public int MaxFaces { get; set; } = 50;

        public ScrfdDetector(string modelPath, SessionOptions options)
        {
            session = new InferenceSession(modelPath, options);
            inputName = session.InputMetadata.Keys.First();
            var metaNames = session.OutputMetadata.Keys.ToList();
            if (metaNames.Count != 9)
                throw new InvalidOperationException($"det_10g.onnx 应有 9 个输出，实际 {metaNames.Count} 个，模型文件可能不是 InsightFace SCRFD。");
            // 按已知的得分/框/关键点顺序请求输出；名字对不上时退回模型图输出顺序
            outputNames = DetOutputNames.All(n => metaNames.Contains(n)) ? DetOutputNames : metaNames.ToArray();
        }

        /// <summary>检测一张图里的全部人脸（原图坐标）。</summary>
        public FaceDetectResult Detect(Bitmap bitmap)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            var sw = Stopwatch.StartNew();
            int srcW = bitmap.Width, srcH = bitmap.Height;

            // 等比缩放到 640 画布左上角（与 scrfd.prepare 一致）
            float ratio = (float)srcH / srcW;
            int newW, newH;
            if (ratio > 1f)
            {
                newH = InputSize;
                newW = Math.Max(1, (int)(InputSize / ratio));
            }
            else
            {
                newW = InputSize;
                newH = Math.Max(1, (int)(InputSize * ratio));
            }
            float detScale = (float)newH / srcH;

            using var mat = FaceImage.ToBgrMat(bitmap);
            using var resized = new Mat();
            Cv2.Resize(mat, resized, new OpenCvSharp.Size(newW, newH), 0, 0, InterpolationFlags.Linear);
            using var canvas = new Mat(new OpenCvSharp.Size(InputSize, InputSize), MatType.CV_8UC3, Scalar.All(0));
            using (var roi = new Mat(canvas, new Rect(0, 0, newW, newH)))
            {
                resized.CopyTo(roi);
            }
            using var rgb = new Mat();
            Cv2.CvtColor(canvas, rgb, ColorConversionCodes.BGR2RGB);

            const int plane = InputSize * InputSize;
            var buffer = new float[3 * plane];
            unsafe
            {
                byte* p = (byte*)rgb.DataPointer;
                for (int i = 0; i < plane; i++)
                {
                    buffer[i] = (p[i * 3 + 0] - 127.5f) / 128f;
                    buffer[plane + i] = (p[i * 3 + 1] - 127.5f) / 128f;
                    buffer[2 * plane + i] = (p[i * 3 + 2] - 127.5f) / 128f;
                }
            }

            var input = new DenseTensor<float>(buffer.AsMemory(), new[] { 1, 3, InputSize, InputSize });
            using var outputs = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) }, outputNames);

            var scoresList = new float[3][];
            var bboxList = new float[3][];
            var kpsList = new float[3][];
            for (int i = 0; i < 3; i++)
            {
                scoresList[i] = Flatten(outputs[i]);
                bboxList[i] = Flatten(outputs[i + Fmc]);
                kpsList[i] = Flatten(outputs[i + Fmc * 2]);
            }

            var candidates = new List<FaceBox>();
            for (int level = 0; level < 3; level++)
            {
                int stride = Strides[level];
                int featW = InputSize / stride;
                int featH = InputSize / stride;
                var scores = scoresList[level];
                var bboxes = bboxList[level];
                var kpss = kpsList[level];
                int n = scores.Length;
                if (bboxes.Length != n * 4 || kpss.Length != n * 10)
                    throw new InvalidDataException($"det_10g 输出尺寸异常：stride {stride} 得分 {n}，框 {bboxes.Length}，关键点 {kpss.Length}");

                for (int idx = 0; idx < n; idx++)
                {
                    float score = scores[idx];
                    if (score < ScoreThreshold) continue;
                    int loc = idx / NumAnchors;
                    float cx = (loc % featW) * stride;
                    float cy = (loc / featW) * stride;

                    float l = bboxes[idx * 4 + 0] * stride;
                    float t = bboxes[idx * 4 + 1] * stride;
                    float r = bboxes[idx * 4 + 2] * stride;
                    float b = bboxes[idx * 4 + 3] * stride;
                    var box = new FaceBox
                    {
                        X1 = (cx - l) / detScale,
                        Y1 = (cy - t) / detScale,
                        X2 = (cx + r) / detScale,
                        Y2 = (cy + b) / detScale,
                        Score = score,
                        Landmarks = new PointF[5],
                    };
                    for (int k = 0; k < 5; k++)
                    {
                        float lx = (cx + kpss[idx * 10 + k * 2 + 0] * stride) / detScale;
                        float ly = (cy + kpss[idx * 10 + k * 2 + 1] * stride) / detScale;
                        box.Landmarks[k] = new PointF(lx, ly);
                    }
                    candidates.Add(box);
                }
            }

            var faces = Nms(candidates, srcW, srcH);
            sw.Stop();
            return new FaceDetectResult
            {
                Faces = faces,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                ImageWidth = srcW,
                ImageHeight = srcH,
            };
        }

        private static float[] Flatten(DisposableNamedOnnxValue value)
        {
            var tensor = value.AsTensor<float>();
            var array = new float[tensor.Length];
            int pos = 0;
            foreach (var v in tensor) array[pos++] = v;
            return array;
        }

        /// <summary>按得分降序做贪心 NMS，并把框裁剪到图像范围内</summary>
        private List<FaceBox> Nms(List<FaceBox> candidates, int width, int height)
        {
            var result = new List<FaceBox>();
            if (candidates.Count == 0) return result;
            var ordered = candidates.OrderByDescending(c => c.Score).ToList();
            foreach (var c in ordered)
            {
                bool suppressed = false;
                for (int i = 0; i < result.Count; i++)
                {
                    if (IoU(result[i], c) > NmsThreshold) { suppressed = true; break; }
                }
                if (suppressed) continue;
                c.X1 = Clamp(c.X1, 0, width);
                c.Y1 = Clamp(c.Y1, 0, height);
                c.X2 = Clamp(c.X2, 0, width);
                c.Y2 = Clamp(c.Y2, 0, height);
                if (c.X2 - c.X1 < 1f || c.Y2 - c.Y1 < 1f) continue;
                result.Add(c);
                if (MaxFaces > 0 && result.Count >= MaxFaces) break;
            }
            return result;
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        private static float IoU(FaceBox a, FaceBox b)
        {
            float x1 = Math.Max(a.X1, b.X1);
            float y1 = Math.Max(a.Y1, b.Y1);
            float x2 = Math.Min(a.X2, b.X2);
            float y2 = Math.Min(a.Y2, b.Y2);
            float iw = x2 - x1, ih = y2 - y1;
            if (iw <= 0 || ih <= 0) return 0f;
            float inter = iw * ih;
            float union = a.Area + b.Area - inter;
            return union <= 0 ? 0f : inter / union;
        }

        public void Dispose()
        {
            session.Dispose();
        }
    }
}
