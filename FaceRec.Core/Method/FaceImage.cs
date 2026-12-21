using OpenCvSharp;
using OpenCvSharp.Extensions;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace FaceRec.Core
{
    /// <summary>图片读写与 Bitmap/Mat 转换的公共方法</summary>
    public static class FaceImage
    {
        public const string ImageFilter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff";

        /// <summary>
        /// 从文件加载位图：先读进内存再解码，统一转成 24bppRgb 独立副本（不锁文件，也不依赖流存活）。
        /// </summary>
        public static Bitmap LoadBitmap(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("图片不存在：" + path, path);
            return LoadBitmap(File.ReadAllBytes(path));
        }

        /// <summary>
        /// 从内存字节（上传的图片）解码位图，统一转成 24bppRgb 独立副本（Web / 小程序后台复用）。
        /// </summary>
        public static Bitmap LoadBitmap(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new ArgumentException("图片数据为空", nameof(bytes));
            using (var ms = new MemoryStream(bytes))
            using (var src = new Bitmap(ms))
            {
                return Convert24(src);
            }
        }

        /// <summary>
        /// 复制成独立的 24bppRgb 位图（调用方负责释放）。
        /// 注意别用 Clone：从流解码出来的 JPEG 位图 Clone 后仍牵着底层数据，原流释放后再用会报 GDI+ 错误。
        /// </summary>
        public static Bitmap Convert24(Bitmap src)
        {
            if (src == null) return null;
            var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            return dst;
        }

        /// <summary>Bitmap → OpenCV BGR 三通道 Mat（调用方负责释放）</summary>
        public static Mat ToBgrMat(Bitmap bitmap)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            var mat = BitmapConverter.ToMat(bitmap);
            if (mat.Type() == MatType.CV_8UC3) return mat;
            var bgr = new Mat();
            var type = mat.Type();
            if (type == MatType.CV_8UC4) Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
            else if (type == MatType.CV_8UC1) Cv2.CvtColor(mat, bgr, ColorConversionCodes.GRAY2BGR);
            else mat.ConvertTo(bgr, MatType.CV_8UC3);
            mat.Dispose();
            return bgr;
        }
    }
}
