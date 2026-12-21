using OpenCvSharp;
using OpenCvSharp.Extensions;
using System;
using System.Drawing;

namespace FaceRec.Core
{
    /// <summary>
    /// OpenCvSharp 摄像头采集：打开 / 抓一帧 / 关闭。
    /// <para>依次尝试 DSHOW → MSMF → ANY；打不开时给出原因，界面可退回「打开图片」演示全流程。</para>
    /// </summary>
    public sealed class CameraSession : IDisposable
    {
        private VideoCapture capture;

        public bool IsOpen => capture != null && capture.IsOpened();
        public int FrameWidth { get; private set; }
        public int FrameHeight { get; private set; }

        public bool Open(int index, out string error)
        {
            error = null;
            Close();
            string lastError = null;
            foreach (var api in new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF, VideoCaptureAPIs.ANY })
            {
                VideoCapture cap = null;
                try
                {
                    cap = new VideoCapture(index, api);
                    if (cap.IsOpened())
                    {
                        cap.Set(VideoCaptureProperties.FrameWidth, 1280);
                        cap.Set(VideoCaptureProperties.FrameHeight, 720);
                        capture = cap;
                        FrameWidth = (int)cap.Get(VideoCaptureProperties.FrameWidth);
                        FrameHeight = (int)cap.Get(VideoCaptureProperties.FrameHeight);
                        return true;
                    }
                    cap.Dispose();
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    try { cap?.Dispose(); } catch { }
                }
            }
            error = lastError ?? $"未找到可用摄像头（索引 {index}）";
            return false;
        }

        /// <summary>抓一帧（24bppRgb 位图，调用方负责释放）；抓不到返回 null。</summary>
        public Bitmap Grab()
        {
            if (!IsOpen) return null;
            try
            {
                using var mat = new Mat();
                if (!capture.Read(mat) || mat.Empty()) return null;
                return FaceImage.Convert24(BitmapConverter.ToBitmap(mat));
            }
            catch
            {
                return null;
            }
        }

        public void Close()
        {
            if (capture == null) return;
            try
            {
                capture.Release();
                capture.Dispose();
            }
            catch { }
            capture = null;
        }

        public void Dispose()
        {
            Close();
        }
    }
}
