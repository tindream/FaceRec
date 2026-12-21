using System;

namespace FaceRec.Core
{
    /// <summary>
    /// 进程级共享：一份人脸引擎（延迟初始化，可切换 CPU / GPU）+ 一份底库。
    /// <para>「人脸注册与识别」页和「底库管理」页共用同一个底库实例，底库变更通过 Changed 事件通知。</para>
    /// </summary>
    public static class FaceContext
    {
        private static readonly object EngineSync = new object();
        private static readonly object GallerySync = new object();
        private static FaceEngine engine;
        private static bool requestedGpu;
        private static FaceGallery gallery;

        /// <summary>1:N 判定阈值默认值：ArcFace 同人 0.6~0.8、异人 &lt;0.3；1:N 宁严，0.50 起步</summary>
        public const float DefaultThreshold = 0.50f;
        /// <summary>疑似重复注册/同一人的提示阈值</summary>
        public const float DuplicateThreshold = 0.55f;
        /// <summary>静默活体判定阈值默认值：真实人脸概率 ≥ 该值才放行（照片/屏幕翻拍通常远低于 0.5）</summary>
        public const float DefaultLivenessThreshold = 0.60f;

        /// <summary>
        /// 取共享底库（首次访问时自动 Load）。加载失败会抛出异常，由调用方提示。
        /// </summary>
        public static FaceGallery Gallery
        {
            get
            {
                lock (GallerySync)
                {
                    if (gallery == null)
                    {
                        var g = new FaceGallery(FaceGallery.DefaultFolder);
                        g.Load();
                        gallery = g;
                    }
                    return gallery;
                }
            }
        }

        /// <summary>
        /// 取共享引擎；首次调用或 GPU 开关变化时创建。失败不抛异常，通过 error 返回原因。
        /// </summary>
        public static FaceEngine TryGetEngine(bool useGpu, out string error)
        {
            lock (EngineSync)
            {
                if (engine != null && requestedGpu == useGpu)
                {
                    error = null;
                    return engine;
                }
                try
                {
                    var created = new FaceEngine(ModelPaths.ResolveModelsDir(), useGpu);
                    engine?.Dispose();
                    engine = created;
                    requestedGpu = useGpu;
                    error = null;
                    return engine;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return null;
                }
            }
        }

        /// <summary>释放引擎（切换设备时内部也会调用；退出时由 App 调用）。</summary>
        public static void Dispose()
        {
            lock (EngineSync)
            {
                engine?.Dispose();
                engine = null;
            }
        }
    }
}
