using OpenCvSharp;
using OpenCvSharp.Extensions;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace FaceRec.Core
{
    /// <summary>一个摄像头设备：Index 为 OpenCV / DirectShow 使用的设备序号。</summary>
    public sealed class CameraDevice
    {
        public int Index { get; }
        public string Name { get; }
        public CameraDevice(int index, string name)
        {
            Index = index;
            Name = name;
        }
        public override string ToString() => Name;
    }

    /// <summary>
    /// OpenCvSharp 摄像头采集：打开 / 抓一帧 / 关闭。
    /// <para>依次尝试 MSMF → DSHOW，并探测真实画面（全黑帧视为失败）；打不开时给出原因，界面可退回「打开图片」演示全流程。</para>
    /// </summary>
    public sealed class CameraSession : IDisposable
    {
        static CameraSession()
        {
            // 关键：OpenCV MSMF 后端默认启用硬件转换（GPU 色彩空间转换），在本机多个摄像头（尤其是
            // 外接 Usb HDCamera）上会导致打开耗时 10~40 秒、Set 分辨率卡顿 20 多秒，甚至拿不到帧；
            // 关闭后 MSMF 打开 720p 从 30 多秒降到 ~0.1 秒，出帧稳定。必须在首次创建 VideoCapture 前设置。
            Environment.SetEnvironmentVariable("OPENCV_VIDEOIO_MSMF_ENABLE_HW_TRANSFORMS", "0");
        }

        private VideoCapture capture;

        // ===== DirectShow 设备枚举（顺序与 OpenCV DSHOW 的 index 一致） =====
        [ComImport, Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICreateDevEnum
        {
            [PreserveSig]
            int CreateClassEnumerator([In] ref Guid pType, out IEnumMoniker ppEnumMoniker, int dwFlags);
        }

        [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyBagCamera
        {
            [PreserveSig]
            int Read([MarshalAs(UnmanagedType.LPWStr)] string pszPropName,
                     [In, Out, MarshalAs(UnmanagedType.Struct)] ref object pVar,
                     IntPtr pErrorLog);
        }

        private static readonly Guid CLSID_SystemDeviceEnum = new Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
        private static readonly Guid CLSID_VideoInputDeviceCategory = new Guid("860BB310-5D01-11d0-BD3B-00A0C911CE86");

        /// <summary>
        /// 枚举本机视频采集设备（外接 USB 摄像头、采集卡等）。返回顺序即 OpenCV DSHOW 的 index；
        /// 枚举失败或无设备时返回空列表，不抛异常。
        /// </summary>
        public static IList<CameraDevice> ListDevices()
        {
            var list = new List<CameraDevice>();
            ICreateDevEnum devEnum = null;
            IEnumMoniker enumMoniker = null;
            try
            {
                var type = Type.GetTypeFromCLSID(CLSID_SystemDeviceEnum);
                if (type == null) return list;
                devEnum = (ICreateDevEnum)Activator.CreateInstance(type);
                Guid category = CLSID_VideoInputDeviceCategory;
                if (devEnum.CreateClassEnumerator(ref category, out enumMoniker, 0) != 0 || enumMoniker == null) return list;

                var moniker = new IMoniker[1];
                while (enumMoniker.Next(1, moniker, IntPtr.Zero) == 0 && moniker[0] != null)
                {
                    string name = null;
                    object bagObj = null;
                    try
                    {
                        Guid iid = typeof(IPropertyBagCamera).GUID;
                        moniker[0].BindToStorage(null, null, ref iid, out bagObj);
                        var bag = bagObj as IPropertyBagCamera;
                        if (bag != null)
                        {
                            object val = null;
                            if (bag.Read("FriendlyName", ref val, IntPtr.Zero) == 0) name = val as string;
                        }
                    }
                    catch { }
                    finally
                    {
                        if (bagObj != null) Marshal.ReleaseComObject(bagObj);
                        Marshal.ReleaseComObject(moniker[0]);
                        moniker[0] = null;
                    }
                    list.Add(new CameraDevice(list.Count, string.IsNullOrWhiteSpace(name) ? $"摄像头 {list.Count + 1}" : name.Trim()));
                }
            }
            catch { }
            finally
            {
                if (enumMoniker != null) Marshal.ReleaseComObject(enumMoniker);
                if (devEnum != null) Marshal.ReleaseComObject(devEnum);
            }
            return list;
        }

        public bool IsOpen => capture != null && capture.IsOpened();
        public int FrameWidth { get; private set; }
        public int FrameHeight { get; private set; }
        /// <summary>实际生效的采集后端（探测通过的那个）</summary>
        public VideoCaptureAPIs Api { get; private set; }
        public string ApiName => Api.ToString();

        /// <summary>打开探测到的首个有效帧，下次 Grab() 优先返回它（避免首帧延迟）</summary>
        private Bitmap pendingFrame;

        /// <summary>探测后端时最多读多少帧 / 最多等多久（全黑或无帧即换下一个后端）</summary>
        private const int ProbeMaxFrames = 6;
        private const int ProbeMaxMs = 3500;

        /// <summary>
        /// 打开摄像头。按 MSMF → DSHOW 依次尝试，每个后端都要真的读到「非全黑」画面才算成功：
        /// 实测部分摄像头（如外接 USB 摄像头）在 DSHOW 下默认 1280×720 会一直吐全黑帧，
        /// 或设备被 Windows 相机 / 设置占用时 DSHOW 只给黑帧，因此不能只看 IsOpened()。
        /// </summary>
        public bool Open(int index, out string error)
        {
            error = null;
            Close();
            string lastError = null;
            foreach (var api in new[] { VideoCaptureAPIs.MSMF, VideoCaptureAPIs.DSHOW })
            {
                VideoCapture cap = null;
                try
                {
                    cap = new VideoCapture(index, api);
                    if (!cap.IsOpened())
                    {
                        lastError = $"{api} 后端无法打开该设备";
                        cap.Dispose();
                        continue;
                    }
                    cap.Set(VideoCaptureProperties.FrameWidth, 1280);
                    cap.Set(VideoCaptureProperties.FrameHeight, 720);

                    Bitmap first = null;
                    string failure = "未读取到画面";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    using (var mat = new Mat())
                    {
                        for (int i = 0; i < ProbeMaxFrames && sw.ElapsedMilliseconds < ProbeMaxMs; i++)
                        {
                            if (!cap.Read(mat) || mat.Empty())
                            {
                                failure = "读取画面失败";
                                System.Threading.Thread.Sleep(30);
                                continue;
                            }
                            var mean = Cv2.Mean(mat);
                            double brightness = (mean.Val0 + mean.Val1 + mean.Val2) / 3.0;
                            if (brightness <= 1.0)
                            {
                                failure = "画面全黑（设备可能被其他程序占用，或该后端不兼容）";
                                System.Threading.Thread.Sleep(30);
                                continue;
                            }
                            using (var raw = BitmapConverter.ToBitmap(mat))
                            {
                                first = FaceImage.Convert24(raw);
                            }
                            break;
                        }
                    }
                    if (first == null)
                    {
                        try { cap.Release(); } catch { }
                        cap.Dispose();
                        lastError = $"{api}：{failure}";
                        continue;
                    }
                    capture = cap;
                    Api = api;
                    pendingFrame?.Dispose();
                    pendingFrame = first;
                    FrameWidth = (int)cap.Get(VideoCaptureProperties.FrameWidth);
                    FrameHeight = (int)cap.Get(VideoCaptureProperties.FrameHeight);
                    return true;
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
            if (pendingFrame != null)
            {
                var first = pendingFrame;
                pendingFrame = null;
                return first;
            }
            if (!IsOpen) return null;
            try
            {
                using var mat = new Mat();
                if (!capture.Read(mat) || mat.Empty()) return null;
                using (var raw = BitmapConverter.ToBitmap(mat))
                {
                    return FaceImage.Convert24(raw);
                }
            }
            catch
            {
                return null;
            }
        }

        public void Close()
        {
            pendingFrame?.Dispose();
            pendingFrame = null;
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
