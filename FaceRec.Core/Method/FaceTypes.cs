using System;
using System.Collections.Generic;
using System.Drawing;

namespace FaceRec.Core
{
    /// <summary>一张人脸的检测结果（原图坐标）</summary>
    public sealed class FaceBox
    {
        public float X1 { get; set; }
        public float Y1 { get; set; }
        public float X2 { get; set; }
        public float Y2 { get; set; }
        public float Score { get; set; }
        /// <summary>5 点关键点：左眼、右眼、鼻尖、左嘴角、右嘴角</summary>
        public PointF[] Landmarks { get; set; }

        public float Width => X2 - X1;
        public float Height => Y2 - Y1;
        public float Area => Math.Max(0, Width) * Math.Max(0, Height);
        public float CenterX => (X1 + X2) / 2f;
        public float CenterY => (Y1 + Y2) / 2f;
        public RectangleF Rect => new RectangleF(X1, Y1, Width, Height);
    }

    public sealed class FaceDetectResult
    {
        public List<FaceBox> Faces { get; set; } = new List<FaceBox>();
        public double ElapsedMs { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
    }

    /// <summary>1:N 检索的一条候选（同一人只保留最高分的那条特征）</summary>
    public sealed class FaceMatch
    {
        public int PersonId { get; set; }
        public string Name { get; set; }
        /// <summary>人员类型（空 = 未分类）</summary>
        public string Type { get; set; }
        public float Score { get; set; }
        public int EmbeddingIndex { get; set; }
        public DateTime CreatedLocal { get; set; }
        public string ThumbFile { get; set; }
    }
}
