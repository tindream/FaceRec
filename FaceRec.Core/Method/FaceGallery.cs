using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;

namespace FaceRec.Core
{
    /// <summary>底库里的一个人：一个姓名可挂多条样脸特征（多张照片提高命中率）。</summary>
    public sealed class GalleryPerson
    {
        public int Id { get; set; }
        public string Name { get; set; }
        /// <summary>人员类型 / 分类（批量导入时取所在文件夹名，如 工人 / 学生 / 职工；空 = 未分类）</summary>
        public string Type { get; set; }
        public long CreatedUtcTicks { get; set; }
        /// <summary>注册来源（图片文件名或"摄像头拍照"）</summary>
        public string Source { get; set; }
        /// <summary>缩略图相对路径（thumbs/&lt;id&gt;.jpg）</summary>
        public string ThumbFile { get; set; }
        public List<float[]> Embeddings { get; set; } = new List<float[]>();

        public DateTime CreatedLocal => new DateTime(CreatedUtcTicks, DateTimeKind.Utc).ToLocalTime();
        public int SampleCount => Embeddings == null ? 0 : Embeddings.Count;
    }

    /// <summary>
    /// 人脸底库：归一化特征 + 姓名/时间/缩略图，整体存一个二进制文件 gallery.bin，缩略图存 thumbs/。
    /// <para>格式：magic "FACEGAL1" + version + count + 每人 {Id, Name, [Type], Ticks, Source, ThumbFile, [特征...]}。</para>
    /// <para>version 2 起在 Name 后增加 Type 字段；仍兼容读取 version 1（Type 视为空）。</para>
    /// <para>每次增删后整库重写（先写 .tmp 再替换），10 万人以内足够快。</para>
    /// </summary>
    public sealed class FaceGallery
    {
        public const int EmbeddingDim = 512;
        private const string Magic = "FACEGAL1";
        private const int Version = 2;
        private const int MinSupportedVersion = 1;

        private struct GalleryTag
        {
            public GalleryPerson Person;
            public int EmbIndex;
        }

        private readonly List<GalleryPerson> people = new List<GalleryPerson>();
        private readonly List<GalleryTag> tags = new List<GalleryTag>();
        private readonly FlatIndex index = new FlatIndex(EmbeddingDim);
        private int nextId = 1;
        /// <summary>批量导入期间暂不重建索引 / 落盘，统一在 EndBatch 时处理</summary>
        private bool batchMode;

        public string Folder { get; private set; }
        public IReadOnlyList<GalleryPerson> People => people;
        public int PersonCount => people.Count;
        public int TotalEmbeddings => tags.Count;
        public string GalleryFile => Path.Combine(Folder, "gallery.bin");

        /// <summary>底库增删改后触发（在调用线程上，界面注意切回 UI 线程）</summary>
        public event Action Changed;

        public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, "Gallery");

        public FaceGallery(string folder)
        {
            Folder = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder;
            EnsureFolders();
        }

        private void EnsureFolders()
        {
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(Path.Combine(Folder, "thumbs"));
        }

        #region 读写
        public void Load()
        {
            people.Clear();
            tags.Clear();
            nextId = 1;
            var file = GalleryFile;
            if (!File.Exists(file))
            {
                index.Clear();
                return;
            }
            using (var br = new BinaryReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read), Encoding.UTF8))
            {
                string magic = Encoding.ASCII.GetString(br.ReadBytes(Magic.Length));
                if (magic != Magic) throw new InvalidDataException("底库文件格式不正确（magic 不匹配）：" + file);
                int version = br.ReadInt32();
                if (version < MinSupportedVersion || version > Version)
                    throw new InvalidDataException($"底库文件版本不支持：{version}（当前支持 {MinSupportedVersion}~{Version}）");
                int n = br.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    var p = new GalleryPerson
                    {
                        Id = br.ReadInt32(),
                        Name = br.ReadString(),
                        Type = version >= 2 ? br.ReadString() : "",
                        CreatedUtcTicks = br.ReadInt64(),
                        Source = br.ReadString(),
                        ThumbFile = br.ReadString(),
                    };
                    int ec = br.ReadInt32();
                    for (int j = 0; j < ec; j++)
                    {
                        int dim = br.ReadInt32();
                        if (dim != EmbeddingDim) throw new InvalidDataException($"底库第 {p.Id} 号人员的特征维度为 {dim}，应为 {EmbeddingDim}。");
                        var emb = new float[dim];
                        for (int k = 0; k < dim; k++) emb[k] = br.ReadSingle();
                        p.Embeddings.Add(emb);
                    }
                    people.Add(p);
                    if (p.Id >= nextId) nextId = p.Id + 1;
                }
            }
            RebuildIndex();
        }

        private void Save()
        {
            EnsureFolders();
            var file = GalleryFile;
            var tmp = file + ".tmp";
            using (var bw = new BinaryWriter(new FileStream(tmp, FileMode.Create, FileAccess.Write), Encoding.UTF8))
            {
                bw.Write(Encoding.ASCII.GetBytes(Magic));
                bw.Write(Version);
                bw.Write(people.Count);
                foreach (var p in people)
                {
                    bw.Write(p.Id);
                    bw.Write(p.Name ?? "");
                    bw.Write(p.Type ?? "");
                    bw.Write(p.CreatedUtcTicks);
                    bw.Write(p.Source ?? "");
                    bw.Write(p.ThumbFile ?? "");
                    bw.Write(p.Embeddings.Count);
                    foreach (var emb in p.Embeddings)
                    {
                        bw.Write(emb.Length);
                        for (int i = 0; i < emb.Length; i++) bw.Write(emb[i]);
                    }
                }
            }
            File.Move(tmp, file, true);
        }

        private void RebuildIndex()
        {
            tags.Clear();
            var vectors = new List<float[]>();
            foreach (var p in people)
            {
                for (int i = 0; i < p.Embeddings.Count; i++)
                {
                    var emb = p.Embeddings[i];
                    tags.Add(new GalleryTag { Person = p, EmbIndex = i });
                    vectors.Add(emb);
                }
            }
            index.Build(vectors);
        }

        private void RaiseChanged()
        {
            Changed?.Invoke();
        }
        #endregion

        #region 增删改
        public GalleryPerson FindByName(string name)
        {
            name = (name ?? "").Trim();
            return people.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>按「类型 + 姓名」查找（同名的学生 / 职工 / 工人视为不同人员）。</summary>
        public GalleryPerson FindByTypeAndName(string type, string name)
        {
            type = (type ?? "").Trim();
            name = (name ?? "").Trim();
            return people.FirstOrDefault(p =>
                string.Equals(p.Type ?? "", type, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public GalleryPerson FindById(int id)
        {
            return people.FirstOrDefault(p => p.Id == id);
        }

        /// <summary>新注册一人（写入底库并保存），类型为空。</summary>
        public GalleryPerson Add(string name, float[] embedding, string source, Bitmap alignedThumb)
        {
            return Add("", name, embedding, source, alignedThumb);
        }

        /// <summary>新注册一人（写入底库并保存），带人员类型。</summary>
        public GalleryPerson Add(string type, string name, float[] embedding, string source, Bitmap alignedThumb)
        {
            type = (type ?? "").Trim();
            name = (name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("姓名不能为空");
            if (embedding == null || embedding.Length != EmbeddingDim)
                throw new ArgumentException($"特征维度应为 {EmbeddingDim}", nameof(embedding));

            var p = new GalleryPerson
            {
                Id = nextId++,
                Name = name,
                Type = type,
                CreatedUtcTicks = DateTime.UtcNow.Ticks,
                Source = source ?? "",
                Embeddings = new List<float[]> { FlatIndex.NormalizeCopy(embedding) },
            };
            SaveThumb(p, alignedThumb);
            people.Add(p);
            PublishChange();
            return p;
        }

        /// <summary>给已有人员追加一条样脸特征。</summary>
        public void AddEmbedding(GalleryPerson person, float[] embedding, Bitmap alignedThumb)
        {
            if (person == null) throw new ArgumentNullException(nameof(person));
            if (embedding == null || embedding.Length != EmbeddingDim)
                throw new ArgumentException($"特征维度应为 {EmbeddingDim}", nameof(embedding));
            person.Embeddings.Add(FlatIndex.NormalizeCopy(embedding));
            if (string.IsNullOrEmpty(person.ThumbFile)) SaveThumb(person, alignedThumb);
            PublishChange();
        }

        public bool Remove(int id)
        {
            var p = FindById(id);
            if (p == null) return false;
            people.Remove(p);
            try
            {
                var thumb = ThumbPath(p);
                if (File.Exists(thumb)) File.Delete(thumb);
            }
            catch { }
            PublishChange();
            return true;
        }

        public void Clear()
        {
            people.Clear();
            tags.Clear();
            index.Clear();
            nextId = 1;
            try
            {
                var thumbs = Path.Combine(Folder, "thumbs");
                if (Directory.Exists(thumbs))
                {
                    foreach (var f in Directory.GetFiles(thumbs)) File.Delete(f);
                }
            }
            catch { }
            if (batchMode) RaiseChanged();
            else { Save(); RaiseChanged(); }
        }

        /// <summary>开始批量写入：期间 Add / AddEmbedding 不重建索引也不落盘，最后 EndBatch 统一一次完成。</summary>
        public void BeginBatch()
        {
            batchMode = true;
        }

        /// <summary>结束批量写入：重建检索索引、整库落盘一次并通知界面刷新。</summary>
        public void EndBatch()
        {
            if (!batchMode) return;
            batchMode = false;
            RebuildIndex();
            Save();
            RaiseChanged();
        }

        private void PublishChange()
        {
            if (batchMode) return;
            RebuildIndex();
            Save();
            RaiseChanged();
        }

        /// <summary>切换/新建底库目录并重新加载。</summary>
        public void SwitchFolder(string folder)
        {
            Folder = string.IsNullOrWhiteSpace(folder) ? DefaultFolder : folder;
            EnsureFolders();
            Load();
            RaiseChanged();
        }
        #endregion

        #region 检索
        /// <summary>
        /// 1:N 检索：返回得分 ≥ minScore 的前 topK 个<b>不同人员</b>（同一人多条特征取最高分）。
        /// </summary>
        public List<FaceMatch> Search(float[] query, int topK, float minScore)
        {
            var result = new List<FaceMatch>();
            if (query == null || tags.Count == 0 || topK <= 0) return result;
            // 同一人可能有多条特征，多取一些候选再按人去重
            int rawK = Math.Min(tags.Count, topK * 8);
            var raw = index.Search(query, rawK);
            var seen = new HashSet<int>();
            foreach (var (idx, score) in raw)
            {
                if (score < minScore) break; // 已按分数降序
                var tag = tags[idx];
                if (!seen.Add(tag.Person.Id)) continue;
                result.Add(new FaceMatch
                {
                    PersonId = tag.Person.Id,
                    Name = tag.Person.Name,
                    Type = tag.Person.Type,
                    Score = score,
                    EmbeddingIndex = tag.EmbIndex,
                    CreatedLocal = tag.Person.CreatedLocal,
                    ThumbFile = tag.Person.ThumbFile,
                });
                if (result.Count >= topK) break;
            }
            return result;
        }
        #endregion

        #region 缩略图
        public string ThumbPath(GalleryPerson person)
        {
            if (person == null || string.IsNullOrEmpty(person.ThumbFile)) return null;
            return Path.Combine(Folder, person.ThumbFile.Replace('/', Path.DirectorySeparatorChar));
        }

        private void SaveThumb(GalleryPerson person, Bitmap alignedThumb)
        {
            if (alignedThumb == null) return;
            try
            {
                string rel = $"thumbs/{person.Id}.jpg";
                string full = Path.Combine(Folder, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                alignedThumb.Save(full, ImageFormat.Jpeg);
                person.ThumbFile = rel;
            }
            catch { }
        }

        /// <summary>读取缩略图为独立位图（不锁文件），失败返回 null。</summary>
        public Bitmap LoadThumbBitmap(GalleryPerson person)
        {
            try
            {
                var path = ThumbPath(person);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var src = new Bitmap(fs))
                {
                    return new Bitmap(src);
                }
            }
            catch { return null; }
        }
        #endregion
    }
}
