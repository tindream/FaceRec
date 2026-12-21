using System;
using System.Collections.Generic;
using System.Numerics;

namespace FaceRec.Core
{
    /// <summary>
    /// 扁平特征索引：所有 512 维特征连成一块连续内存，用 SIMD 点积做暴力检索。
    /// <para>1 万条 × 512 维只占约 20MB，单次检索毫秒级；个人非商用万人规模不需要 FAISS 这类近似索引。</para>
    /// </summary>
    public sealed class FlatIndex
    {
        private readonly int dim;
        private float[] data;
        private int count;

        public int Count => count;
        public int Dim => dim;

        public FlatIndex(int dim)
        {
            this.dim = dim;
            data = new float[Math.Max(1024, dim)];
        }

        /// <summary>用归一化特征重建索引（第 i 条在 data[i*dim ..]）。</summary>
        public void Build(IReadOnlyList<float[]> vectors)
        {
            if (vectors == null) throw new ArgumentNullException(nameof(vectors));
            count = vectors.Count;
            int need = count * dim;
            if (data.Length < need) data = new float[Math.Max(need, 1024)];
            for (int i = 0; i < count; i++)
            {
                var v = vectors[i];
                if (v == null || v.Length != dim) throw new ArgumentException($"第 {i} 条特征维度不正确");
                Array.Copy(v, 0, data, i * dim, dim);
            }
        }

        public void Clear()
        {
            count = 0;
        }

        /// <summary>余弦相似度 Top-K（输入须已 L2 归一化），按分数从高到低返回（索引, 分数）。</summary>
        public (int Index, float Score)[] Search(float[] query, int topK)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (query.Length != dim) throw new ArgumentException($"查询特征维度 {query.Length} 与索引维度 {dim} 不一致");
            if (count == 0 || topK <= 0) return Array.Empty<(int, float)>();

            topK = Math.Min(topK, count);
            var topIdx = new int[topK];
            var topScore = new float[topK];
            for (int i = 0; i < topK; i++) { topIdx[i] = -1; topScore[i] = float.NegativeInfinity; }
            float minScore = topScore[topK - 1];
            for (int i = 0; i < count; i++)
            {
                float score = Dot(query, data, i * dim, dim);
                if (score <= minScore) continue;
                int pos = topK - 1;
                while (pos > 0 && score > topScore[pos - 1])
                {
                    topScore[pos] = topScore[pos - 1];
                    topIdx[pos] = topIdx[pos - 1];
                    pos--;
                }
                topScore[pos] = score;
                topIdx[pos] = i;
                minScore = topScore[topK - 1];
            }
            int valid = 0;
            while (valid < topK && topIdx[valid] >= 0) valid++;
            var result = new (int, float)[valid];
            for (int i = 0; i < valid; i++) result[i] = (topIdx[i], topScore[i]);
            return result;
        }

        /// <summary>两个等长 float 向量的点积（SIMD 累加）</summary>
        public static float Dot(float[] query, float[] data, int offset, int dim)
        {
            int i = 0;
            float sum = 0;
            if (Vector.IsHardwareAccelerated && dim >= Vector<float>.Count)
            {
                var acc = Vector<float>.Zero;
                int step = Vector<float>.Count;
                for (; i <= dim - step; i += step)
                    acc += new Vector<float>(query, i) * new Vector<float>(data, offset + i);
                sum = Vector.Dot(acc, Vector<float>.One);
            }
            for (; i < dim; i++) sum += query[i] * data[offset + i];
            return sum;
        }

        /// <summary>把特征归一化（返回新数组，不修改入参）</summary>
        public static float[] NormalizeCopy(float[] embedding)
        {
            if (embedding == null) throw new ArgumentNullException(nameof(embedding));
            var copy = new float[embedding.Length];
            double norm = 0;
            for (int i = 0; i < embedding.Length; i++) { copy[i] = embedding[i]; norm += embedding[i] * (double)embedding[i]; }
            norm = Math.Sqrt(norm);
            if (norm > 1e-10)
            {
                float inv = (float)(1.0 / norm);
                for (int i = 0; i < copy.Length; i++) copy[i] *= inv;
            }
            return copy;
        }
    }
}
