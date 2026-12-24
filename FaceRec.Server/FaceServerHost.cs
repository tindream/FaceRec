using FaceRec.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FaceRec.Server
{
    /// <summary>服务端日志等级（与界面/Paway 的 LevelType 解耦）</summary>
    public enum HostLogLevel
    {
        Info,
        Warn,
        Error,
    }

    /// <summary>
    /// FaceRec.Server 的 HTTP/HTTPS 宿主：封装 Kestrel、接口映射、内嵌 Web 页面与启停。
    /// <para>原 Program.cs 的顶层语句拆分到这里，供 WPF 窗体托管（启动/停止/状态展示）。</para>
    /// </summary>
    public sealed class FaceServerHost
    {
        private readonly ServerOptions opt;
        private readonly Action<HostLogLevel, string> log;
        private FaceApiService svc;
        private WebApplication app;
        private long requestCount;

        public ServerOptions Options => opt;
        public FaceApiService Service => svc;
        public bool IsRunning { get; private set; }
        public long RequestCount => Interlocked.Read(ref requestCount);

        public FaceServerHost(ServerOptions options, Action<HostLogLevel, string> log)
        {
            opt = options ?? throw new ArgumentNullException(nameof(options));
            this.log = log ?? ((l, m) => { });
        }

        private void Log(HostLogLevel level, string message)
        {
            try { log(level, message); } catch { }
        }

        private void Info(string message) => Log(HostLogLevel.Info, message);

        /// <summary>同步完成引擎初始化 / 预热 / 证书准备，再异步启动 Kestrel；返回时已开始监听。</summary>
        public async Task StartAsync()
        {
            if (IsRunning) return;
            try
            {
                Info("FaceRec.Server 启动中…");
                svc = new FaceApiService(opt, Log);
                Info($"引擎：{svc.DeviceText}（模型目录 {svc.ModelsDir}）" +
                     (string.IsNullOrEmpty(svc.GpuFallbackReason) ? "" : "；" + svc.GpuFallbackReason) +
                     $"；活体模型：{(svc.LivenessAvailable ? "已加载" : "未加载（" + svc.LivenessError + "）")}");
                Info($"底库：{svc.PersonCountNow} 人 / {svc.EmbeddingCountNow} 条特征（{svc.GalleryFolder}，本地保存）");

                Info("预热检测/特征/活体…");
                svc.Warmup();
                Info($"预热完成：{svc.WarmupMs} ms");

                X509Certificate2 cert = null;
                if (opt.HttpsPort > 0)
                {
                    string certPath = string.IsNullOrWhiteSpace(opt.CertPath)
                        ? Path.Combine(AppContext.BaseDirectory, "certs", "face-local.pfx")
                        : Path.GetFullPath(opt.CertPath);
                    cert = EnsureCertificate(certPath, opt.CertPassword);
                }

                string indexHtml = LoadEmbedded("FaceRec.Server.wwwroot.index.html");
                string appJs = LoadEmbedded("FaceRec.Server.wwwroot.app.js");
                string styleCss = LoadEmbedded("FaceRec.Server.wwwroot.style.css");

                var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    Args = Array.Empty<string>(),
                    ContentRootPath = AppContext.BaseDirectory,
                });
                builder.Logging.ClearProviders();
                builder.Logging.SetMinimumLevel(LogLevel.Warning);
                builder.WebHost.ConfigureKestrel(k =>
                {
                    k.Limits.MaxRequestBodySize = 25 * 1024 * 1024;
                    Action<ListenOptions> listenHttp = l => l.Protocols = HttpProtocols.Http1;
                    string bind = string.IsNullOrWhiteSpace(opt.Bind) ? "0.0.0.0" : opt.Bind.Trim();
                    if (bind == "0.0.0.0" || bind == "*" || bind == "+")
                    {
                        k.ListenAnyIP(opt.Port, listenHttp);
                        if (opt.HttpsPort > 0) k.ListenAnyIP(opt.HttpsPort, l => l.UseHttps(cert));
                    }
                    else if (bind == "localhost" || bind == "127.0.0.1")
                    {
                        k.ListenLocalhost(opt.Port, listenHttp);
                        if (opt.HttpsPort > 0) k.ListenLocalhost(opt.HttpsPort, l => l.UseHttps(cert));
                    }
                    else
                    {
                        IPAddress addr = IPAddress.Parse(bind);
                        k.Listen(addr, opt.Port, listenHttp);
                        if (opt.HttpsPort > 0) k.Listen(addr, opt.HttpsPort, l => l.UseHttps(cert));
                    }
                });
                builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

                var application = builder.Build();
                app = application;

                // 请求计数 + 不缓存 + 关键写操作日志
                application.Use(async (ctx, next) =>
                {
                    Interlocked.Increment(ref requestCount);
                    ctx.Response.Headers["Cache-Control"] = "no-cache";
                    await next();
                    bool important = ctx.Request.Path.StartsWithSegments("/api/register")
                                     || (HttpMethods.IsDelete(ctx.Request.Method) && ctx.Request.Path.StartsWithSegments("/api/gallery"));
                    if (important)
                    {
                        Info($"{ctx.Request.Method} {ctx.Request.Path} → {ctx.Response.StatusCode}");
                    }
                });
                application.UseCors();

                // 内嵌 Web 页面（与 ScreenShare.Server 相同思路：页面编进 exe，部署只拷程序与模型）
                application.MapGet("/", () => Results.Content(indexHtml, "text/html; charset=utf-8"));
                application.MapGet("/index.html", () => Results.Content(indexHtml, "text/html; charset=utf-8"));
                application.MapGet("/app.js", () => Results.Content(appJs, "application/javascript; charset=utf-8"));
                application.MapGet("/style.css", () => Results.Content(styleCss, "text/css; charset=utf-8"));

                application.MapGet("/api/health", () =>
                {
                    try { return Results.Json(svc.Health()); }
                    catch (Exception ex) { return InternalError("health", ex); }
                });

                application.MapPost("/api/recognize", async (HttpRequest req) =>
                {
                    try
                    {
                        var up = await ReadUploadAsync(req);
                        bool live = BoolField(Field(up.Form, req, "liveness"), true);
                        return Results.Json(svc.Recognize(up.Data, live));
                    }
                    catch (ApiException ex) { return Fail(ex); }
                    catch (Exception ex) { return InternalError("recognize", ex); }
                });

                application.MapPost("/api/register", async (HttpRequest req) =>
                {
                    try
                    {
                        var up = await ReadUploadAsync(req);
                        string name = Field(up.Form, req, "name");
                        bool force = BoolField(Field(up.Form, req, "force"), false);
                        bool live = BoolField(Field(up.Form, req, "liveness"), true);
                        int faceIndex = -1;
                        if (int.TryParse(Field(up.Form, req, "faceIndex"), out int fi)) faceIndex = fi;
                        var result = svc.Register(up.Data, name, force, faceIndex, live);
                        Info($"底库已落盘：{svc.PersonCountNow} 人 / {svc.EmbeddingCountNow} 条特征 → {svc.GalleryFolder}");
                        return Results.Json(result);
                    }
                    catch (ApiException ex) { return Fail(ex); }
                    catch (Exception ex) { return InternalError("register", ex); }
                });

                application.MapGet("/api/gallery", () =>
                {
                    try { return Results.Json(svc.GetGallery()); }
                    catch (Exception ex) { return InternalError("gallery", ex); }
                });

                application.MapDelete("/api/gallery/{id:int}", (int id) =>
                {
                    try { return Results.Json(svc.RemovePerson(id)); }
                    catch (ApiException ex) { return Fail(ex); }
                    catch (Exception ex) { return InternalError("gallery-delete", ex); }
                });

                application.MapGet("/api/thumb/{id:int}", (int id) =>
                {
                    try
                    {
                        var jpg = svc.GetThumbJpeg(id);
                        return jpg == null ? Results.NotFound() : Results.File(jpg, "image/jpeg");
                    }
                    catch (Exception ex) { return InternalError("thumb", ex); }
                });

                await application.StartAsync();
                IsRunning = true;
                PrintBanner();
            }
            catch
            {
                await StopAsync();
                throw;
            }
        }

        public async Task StopAsync()
        {
            var application = app;
            app = null;
            if (application != null)
            {
                try
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    {
                        // 不能捕获调用方的同步上下文（UI 线程同步等待时会死锁）
                        await application.StopAsync(cts.Token).ConfigureAwait(false);
                    }
                }
                catch { }
                try { await application.DisposeAsync().ConfigureAwait(false); }
                catch { }
            }
            var service = svc;
            svc = null;
            if (service != null)
            {
                try { service.Dispose(); } catch { }
            }
            if (IsRunning)
            {
                IsRunning = false;
                Info("服务已停止");
            }
        }

        #region 接口辅助
        private IResult Fail(ApiException ex)
        {
            object body = ex.Body ?? new { ok = false, code = ex.Code, error = ex.Message };
            return Results.Json(body, statusCode: ex.Status);
        }

        private IResult InternalError(string where, Exception ex)
        {
            Log(HostLogLevel.Error, $"[{where}] {ex}");
            return Results.Json(new { ok = false, code = "internal_error", error = ex.Message }, statusCode: 500);
        }

        private static async Task<(byte[] Data, IFormCollection Form, string Source)> ReadUploadAsync(HttpRequest req)
        {
            string ct = req.ContentType ?? "";
            if (ct.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                using (var ms = new MemoryStream())
                {
                    await req.Body.CopyToAsync(ms);
                    return (ms.ToArray(), null, "raw");
                }
            }
            if (!req.HasFormContentType)
                throw new ApiException(400, "bad_request", "请求需为 multipart/form-data（字段名 file 或 image），或直接把图片字节作为 image/* 请求体发送。");
            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("file") ?? form.Files.GetFile("image") ?? (form.Files.Count > 0 ? form.Files[0] : null);
            if (file == null || file.Length == 0)
                throw new ApiException(400, "no_image", "缺少图片文件（表单字段名应为 file 或 image）。");
            if (file.Length > 25 * 1024 * 1024)
                throw new ApiException(413, "image_too_large", "图片文件过大（最多 25 MB）。");
            using (var ms = new MemoryStream())
            {
                await file.CopyToAsync(ms);
                return (ms.ToArray(), form, file.FileName);
            }
        }

        private static string Field(IFormCollection form, HttpRequest req, string name)
        {
            if (form != null)
            {
                var fv = form[name];
                if (fv.Count > 0 && !string.IsNullOrEmpty(fv[0])) return fv[0];
            }
            var q = req.Query[name];
            return q.Count > 0 ? q.ToString() : null;
        }

        private static bool BoolField(string value, bool defaultValue)
        {
            if (string.IsNullOrWhiteSpace(value)) return defaultValue;
            value = value.Trim().ToLowerInvariant();
            return !(value == "0" || value == "false" || value == "no" || value == "off");
        }
        #endregion

        #region 参数解析 / 帮助 / 横幅
        public const string Usage = @"用法：FaceRec.Server.exe [选项]
  --bind <addr>          监听地址：0.0.0.0（默认，所有网卡）或 127.0.0.1（仅本机，供 nginx 反代）
  --port <n>             HTTP 端口（默认 8089）
  --https / --https-port <n>  同时启用 HTTPS（默认 5443）；--https-port 0 表示不启用
  --cert <pfx>           HTTPS 证书路径（默认 输出目录\certs\face-local.pfx）
  --cert-pass <pwd>      证书密码（默认 facetest）
  --cpu                  强制 CPU 推理（默认尝试 DirectML GPU，失败自动回退 CPU）
  --models <dir>         模型目录（默认自动查找输出目录\Models）
  --gallery <dir>        底库目录（本地保存注册数据，默认 输出目录\Gallery）
  --threshold <0~1>      1:N 识别阈值（默认 0.50）
  --live-threshold <0~1> 活体阈值（默认 0.60）
  --public-url <url>     对外访问地址（可选，仅界面显示与一键复制，如 https://域名:9020/）

设置也可在窗口右上角「设置」里修改，保存到程序目录 settings.ini，重启后生效；
命令行参数优先于 settings.ini。";

        public static ServerOptions ParseOptions(string[] args, out string error)
        {
            error = null;
            var opt = new ServerOptions();
            try
            {
                opt.Bind = Arg(args, "--bind") ?? opt.Bind;
                opt.Port = ParseInt(Arg(args, "--port"), opt.Port, "--port", 1);
                string httpsPort = Arg(args, "--https-port");
                if (httpsPort != null) opt.HttpsPort = ParseInt(httpsPort, 5443, "--https-port", 0);
                else if (args.Any(a => a == "--https")) opt.HttpsPort = 5443;
                opt.CertPath = Arg(args, "--cert");
                string pass = Arg(args, "--cert-pass");
                if (pass != null) opt.CertPassword = pass;
                if (args.Any(a => a == "--cpu")) opt.UseGpu = false;
                string models = Arg(args, "--models");
                if (!string.IsNullOrWhiteSpace(models)) opt.ModelsDir = models;
                string gallery = Arg(args, "--gallery");
                if (!string.IsNullOrWhiteSpace(gallery)) opt.GalleryFolder = gallery;
                opt.Threshold = ParseFloat(Arg(args, "--threshold"), opt.Threshold, "--threshold");
                opt.LivenessThreshold = ParseFloat(Arg(args, "--live-threshold"), opt.LivenessThreshold, "--live-threshold");
                string publicUrl = Arg(args, "--public-url");
                if (!string.IsNullOrWhiteSpace(publicUrl)) opt.PublicUrl = publicUrl.Trim();
                return opt;
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == name) return i + 1 < args.Length ? args[i + 1] : "";
                if (args[i].StartsWith(name + "=", StringComparison.Ordinal)) return args[i].Substring(name.Length + 1);
            }
            return null;
        }

        private static int ParseInt(string text, int defaultValue, string name, int min)
        {
            if (text == null) return defaultValue;
            if (!int.TryParse(text, out int v) || v < min || v > 65535) throw new ArgumentException(name + " 需为 " + min + "~65535 的端口号");
            return v;
        }

        private static float ParseFloat(string text, float defaultValue, string name)
        {
            if (text == null) return defaultValue;
            if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) || v <= 0f || v >= 1f)
                throw new ArgumentException(name + " 需为 0~1 之间的小数");
            return v;
        }

        private void PrintBanner()
        {
            var ips = new List<string>();
            try
            {
                foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)) ips.Add(ip.ToString());
            }
            catch { }
            var httpUrls = new List<string> { $"http://localhost:{opt.Port}" };
            foreach (var ip in ips) httpUrls.Add($"http://{ip}:{opt.Port}");
            Info("服务已启动：");
            Info("  Web / 接口（本机）： " + httpUrls[0]);
            if (ips.Count > 0) Info("  局域网（HTTP）：      " + string.Join("  ", ips.Select(ip => $"http://{ip}:{opt.Port}")));
            if (opt.HttpsPort > 0)
            {
                var httpsUrls = new List<string> { $"https://localhost:{opt.HttpsPort}" };
                foreach (var ip in ips) httpsUrls.Add($"https://{ip}:{opt.HttpsPort}");
                Info("  HTTPS（自签证书）：  " + string.Join("  ", httpsUrls));
            }
            if (!string.IsNullOrWhiteSpace(opt.PublicUrl))
                Info("  对外地址：           " + opt.PublicUrl);
            Info("  接口：GET /api/health | POST /api/recognize | POST /api/register | GET /api/gallery | DELETE /api/gallery/{id} | GET /api/thumb/{id}");
            Info("  提示：浏览器摄像头（getUserMedia）只在 localhost 或 HTTPS 下可用；局域网手机访问请用 --https，或改用「选择图片」/小程序。");
        }
        #endregion

        #region 内部工具
        private static string LoadEmbedded(string name)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidOperationException("缺少内嵌页面资源：" + name);
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        private X509Certificate2 EnsureCertificate(string path, string password)
        {
            if (File.Exists(path))
            {
                Info("使用已有 HTTPS 证书：" + path);
                return new X509Certificate2(path, password, X509KeyStorageFlags.Exportable);
            }
            using (var rsa = RSA.Create(2048))
            {
                var req = new CertificateRequest("CN=FaceRec Local", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddDnsName("localhost");
                san.AddIpAddress(IPAddress.Loopback);
                san.AddIpAddress(IPAddress.IPv6Loopback);
                try { san.AddDnsName(Environment.MachineName); } catch { }
                try
                {
                    foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
                        if (ip.AddressFamily == AddressFamily.InterNetwork) san.AddIpAddress(ip);
                }
                catch { }
                req.CertificateExtensions.Add(san.Build());
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                using (var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(397)))
                {
                    byte[] pfx = cert.Export(X509ContentType.Pfx, password);
                    string full = Path.GetFullPath(path);
                    string dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(full, pfx);
                    Info("已生成自签 HTTPS 证书：" + full + "（密码 " + password + "）");
                    return new X509Certificate2(pfx, password, X509KeyStorageFlags.Exportable);
                }
            }
        }
        #endregion
    }
}
