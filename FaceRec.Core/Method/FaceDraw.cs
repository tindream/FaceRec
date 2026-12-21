using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace FaceRec.Core
{
    /// <summary>画在检测框上的标签：文字 + 颜色（已匹配=绿色，未匹配=橙红，仅检测=蓝色）</summary>
    public sealed class FaceLabel
    {
        public string Text { get; set; }
        public Color Color { get; set; }
    }

    /// <summary>在图上画人脸框、5 点关键点和结果标签</summary>
    public static class FaceDraw
    {
        public static readonly Color DetectColor = Color.FromArgb(0, 150, 255);
        public static readonly Color MatchColor = Color.FromArgb(36, 176, 96);
        public static readonly Color RejectColor = Color.FromArgb(226, 84, 62);

        /// <summary>
        /// 复制原图并叠加检测结果；selectedIndex 对应的人脸用黄色高亮（传 -1 不高亮）。
        /// 返回新位图，调用方负责释放。labels 可为 null 或与 faces 等长。
        /// </summary>
        public static Bitmap Compose(Bitmap source, IList<FaceBox> faces, IList<FaceLabel> labels, int selectedIndex)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var copy = FaceImage.Convert24(source);
            if (faces == null || faces.Count == 0) return copy;

            using (var g = Graphics.FromImage(copy))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float scale = Math.Max(1f, Math.Min(copy.Width, copy.Height) / 520f);
                float stroke = 2.2f * scale;
                using var font = new Font("Microsoft YaHei", 13f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                using var textBrush = new SolidBrush(Color.White);
                using var lmBrush = new SolidBrush(Color.White);

                for (int i = 0; i < faces.Count; i++)
                {
                    var f = faces[i];
                    if (f == null) continue;
                    float x = f.X1, y = f.Y1;
                    float w = Math.Max(1f, f.Width), h = Math.Max(1f, f.Height);
                    var label = labels != null && i < labels.Count ? labels[i] : null;
                    Color color = label != null ? label.Color : DetectColor;
                    bool selected = i == selectedIndex;

                    if (selected)
                    {
                        using var glow = new Pen(Color.FromArgb(150, 255, 215, 0), stroke * 3f);
                        g.DrawRectangle(glow, x, y, w, h);
                    }
                    using (var pen = new Pen(color, selected ? stroke * 1.5f : stroke))
                    {
                        g.DrawRectangle(pen, x, y, w, h);
                    }

                    if (f.Landmarks != null)
                    {
                        using var lmPen = new Pen(color, Math.Max(1f, 1.2f * scale));
                        float r = 2.4f * scale;
                        foreach (var p in f.Landmarks)
                        {
                            g.FillEllipse(lmBrush, p.X - r, p.Y - r, r * 2, r * 2);
                            g.DrawEllipse(lmPen, p.X - r, p.Y - r, r * 2, r * 2);
                        }
                    }

                    string text = label != null && !string.IsNullOrEmpty(label.Text)
                        ? label.Text
                        : $"{(selected ? "★ " : "")}人脸{i + 1} {f.Score:0.00}";
                    var size = g.MeasureString(text, font);
                    float pad = 3f * scale;
                    float lx = x;
                    float ly = y - size.Height - pad * 2;
                    if (ly < 0) ly = y; // 框在图片顶部时标签放进框内
                    if (lx + size.Width + pad * 2 > copy.Width) lx = Math.Max(0, copy.Width - size.Width - pad * 2);
                    using (var bg = new SolidBrush(color))
                    {
                        g.FillRectangle(bg, lx, ly, size.Width + pad * 2, size.Height + pad);
                    }
                    g.DrawString(text, font, textBrush, lx + pad, ly + pad / 2);
                }
            }
            return copy;
        }
    }
}
