(function () {
  'use strict';

  // 子路径部署（如 /facerec/）或根路径部署均可正确拼接接口地址
  var API_BASE = location.pathname.replace(/\/[^\/]*$/, '');

  var $ = function (id) { return document.getElementById(id); };
  var els = {
    video: $('video'), viewport: $('viewport'), viewportMask: $('viewportMask'), viewportHint: $('viewportHint'),
    camState: $('camState'), btnShot: $('btnShot'), btnShotReg: $('btnShotReg'), btnSwitch: $('btnSwitch'),
    fileInput: $('fileInput'), chkLive: $('chkLive'), hint: $('hint'), optNote: $('optNote'),
    previewWrap: $('previewWrap'), preview: $('preview'), previewOverlay: $('previewOverlay'),
    summary: $('summary'), faceList: $('faceList'), nameInput: $('nameInput'), btnRegister: $('btnRegister'),
    timings: $('timings'), resultPill: $('resultPill'), galCount: $('galCount'), galleryGrid: $('galleryGrid'),
    galleryEmpty: $('galleryEmpty'), btnRefresh: $('btnRefresh'),
    chipServer: $('chipServer'), chipDevice: $('chipDevice'), chipGallery: $('chipGallery'), chipLive: $('chipLive')
  };

  var state = {
    stream: null,
    cameraReady: false,
    facingMode: 'user',
    busy: false,
    currentBlob: null,
    currentResult: null,
    previewUrl: null
  };

  function fmt(v, digits) {
    return (typeof v === 'number' && isFinite(v)) ? v.toFixed(digits) : '—';
  }

  function escapeHtml(s) {
    return String(s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  function setChip(el, text, cls) {
    el.textContent = text;
    el.className = 'chip' + (cls ? ' ' + cls : '');
  }

  function setHint(text, kind) {
    els.hint.textContent = text;
    els.hint.className = 'hint-box' + (kind ? ' ' + kind : '');
  }

  function isLocalhost() {
    var h = location.hostname;
    return h === 'localhost' || h === '127.0.0.1' || h === '[::1]' || h === '';
  }

  function hasCameraSupport() {
    return !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
  }

  function updateButtons() {
    var camDisabled = state.busy || !state.cameraReady;
    els.btnShot.disabled = camDisabled;
    els.btnShotReg.disabled = camDisabled;
    els.btnSwitch.disabled = camDisabled;
    els.btnRegister.disabled = state.busy || !state.currentBlob;
  }

  /* ---------------- 健康检查 ---------------- */
  async function loadHealth() {
    try {
      var res = await fetch(API_BASE + '/api/health', { cache: 'no-store' });
      var h = await res.json();
      if (!h.ok) throw new Error(h.error || '健康检查失败');
      setChip(els.chipServer, '服务正常', 'ok');
      setChip(els.chipDevice, '设备：' + h.device, h.isGpu ? 'ok' : '');
      setChip(els.chipGallery, '底库：' + h.gallery.persons + ' 人 / ' + h.gallery.embeddings + ' 条', '');
      if (h.livenessAvailable) setChip(els.chipLive, '活体：可用（阈值 ' + h.livenessThreshold.toFixed(2) + '）', 'ok');
      else setChip(els.chipLive, '活体：未加载', 'warn');
      els.optNote.textContent = '识别阈值 ' + h.threshold.toFixed(2) + ' · 活体阈值 ' + h.livenessThreshold.toFixed(2) + '（后台统一配置）';
    } catch (e) {
      setChip(els.chipServer, '连接失败：' + e.message, 'err');
    }
  }

  /* ---------------- 摄像头 ---------------- */
  function stopCamera() {
    if (state.stream) {
      state.stream.getTracks().forEach(function (t) { t.stop(); });
      state.stream = null;
    }
    els.video.srcObject = null;
    state.cameraReady = false;
  }

  async function startCamera() {
    stopCamera();
    els.viewport.classList.toggle('mirror', state.facingMode === 'user');
    if (!hasCameraSupport()) {
      updateButtons();
      els.camState.textContent = '摄像头不可用';
      els.camState.className = 'pill warn';
      els.viewportMask.classList.remove('hide');
      els.viewportHint.textContent = (location.protocol === 'http:' && !isLocalhost())
        ? '当前是 HTTP 局域网地址，浏览器禁止打开摄像头。请改用 HTTPS 访问，或点「选择图片」。'
        : '当前浏览器不支持摄像头，请改用「选择图片」。';
      return;
    }
    els.viewportMask.classList.remove('hide');
    els.viewportHint.textContent = '正在打开摄像头…';
    els.camState.textContent = '打开中…';
    els.camState.className = 'pill';
    try {
      var stream = await navigator.mediaDevices.getUserMedia({
        audio: false,
        video: {
          facingMode: state.facingMode === 'environment' ? { ideal: 'environment' } : { ideal: 'user' },
          width: { ideal: 1280 }, height: { ideal: 720 }
        }
      });
      state.stream = stream;
      els.video.srcObject = stream;
      try { await els.video.play(); } catch (e) { /* 自动播放被阻止时忽略，静音视频通常可播 */ }
      state.cameraReady = true;
      els.camState.textContent = '摄像头就绪';
      els.camState.className = 'pill ok';
      els.viewportMask.classList.add('hide');
    } catch (e) {
      state.cameraReady = false;
      els.camState.textContent = '摄像头未打开';
      els.camState.className = 'pill warn';
      els.viewportMask.classList.remove('hide');
      var msg;
      if (e && e.name === 'NotAllowedError') msg = '摄像头权限被拒绝：请在浏览器地址栏允许摄像头后刷新，或点「选择图片」。';
      else if (e && e.name === 'NotFoundError') msg = '没有检测到摄像头，请点「选择图片」。';
      else msg = '无法打开摄像头：' + ((e && e.message) || e) + '，可点「选择图片」。';
      els.viewportHint.textContent = msg;
    }
    updateButtons();
  }

  function snapshot() {
    return new Promise(function (resolve) {
      var v = els.video;
      if (!v.videoWidth || !v.videoHeight) { resolve(null); return; }
      var c = document.createElement('canvas');
      c.width = v.videoWidth;
      c.height = v.videoHeight;
      c.getContext('2d').drawImage(v, 0, 0, c.width, c.height);
      c.toBlob(function (blob) { resolve(blob); }, 'image/jpeg', 0.9);
    });
  }

  /* ---------------- 预览与画框 ---------------- */
  function setPreview(blob, result) {
    if (state.previewUrl) {
      URL.revokeObjectURL(state.previewUrl);
      state.previewUrl = null;
    }
    state.currentBlob = blob;
    state.currentResult = result || null;
    state.previewUrl = URL.createObjectURL(blob);
    els.previewWrap.hidden = false;
    els.previewOverlay.width = 0;
    els.previewOverlay.height = 0;
    els.preview.onload = function () { drawBoxes(); };
    els.preview.src = state.previewUrl;
    if (result) drawBoxes();
    updateButtons();
  }

  function roundRect(ctx, x, y, w, h, r) {
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.lineTo(x + w - r, y);
    ctx.quadraticCurveTo(x + w, y, x + w, y + r);
    ctx.lineTo(x + w, y + h - r);
    ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
    ctx.lineTo(x + r, y + h);
    ctx.quadraticCurveTo(x, y + h, x, y + h - r);
    ctx.lineTo(x, y + r);
    ctx.quadraticCurveTo(x, y, x + r, y);
    ctx.closePath();
  }

  function drawBoxes() {
    var img = els.preview, canvas = els.previewOverlay, res = state.currentResult;
    var cssW = img.clientWidth, cssH = img.clientHeight;
    if (!res || !res.faces || !res.faces.length || cssW < 2 || cssH < 2 || !img.naturalWidth) {
      canvas.width = 0;
      canvas.height = 0;
      return;
    }
    var dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(cssW * dpr);
    canvas.height = Math.round(cssH * dpr);
    var ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, cssW, cssH);
    var sx = cssW / res.width, sy = cssH / res.height;
    res.faces.forEach(function (f) {
      var x = f.box.x1 * sx, y = f.box.y1 * sy;
      var w = (f.box.x2 - f.box.x1) * sx, h = (f.box.y2 - f.box.y1) * sy;
      var color = f.blockedByLiveness ? '#ef4444' : (f.recognized ? '#22c55e' : '#38bdf8');
      ctx.lineWidth = 2.5;
      ctx.strokeStyle = color;
      ctx.strokeRect(x, y, w, h);
      if (f.landmarks) {
        ctx.fillStyle = color;
        f.landmarks.forEach(function (p) {
          ctx.beginPath();
          ctx.arc(p.x * sx, p.y * sy, 3, 0, Math.PI * 2);
          ctx.fill();
        });
      }
      var label = f.blockedByLiveness
        ? '非活体 ' + fmt(f.liveness, 2)
        : (f.recognized ? (f.name + ' ' + fmt(f.matchScore, 3)) : ('未识别 ' + fmt(f.score, 2)));
      ctx.font = '600 13px ' + getComputedStyle(document.body).fontFamily;
      var tw = ctx.measureText(label).width + 12;
      var ly = y - 22;
      if (ly < 2) ly = y + 4;
      ctx.fillStyle = color;
      roundRect(ctx, x, ly, tw, 20, 5);
      ctx.fill();
      ctx.fillStyle = '#ffffff';
      ctx.textBaseline = 'middle';
      ctx.fillText(label, x + 6, ly + 10.5);
    });
  }

  /* ---------------- 识别 ---------------- */
  function renderResult(data) {
    state.currentResult = data;
    var primary = data.primaryIndex >= 0 && data.faces[data.primaryIndex] ? data.faces[data.primaryIndex] : null;
    if (!data.faces.length) {
      els.resultPill.textContent = '未检测到人脸';
      els.resultPill.className = 'pill warn';
    } else if (primary && primary.blockedByLiveness) {
      els.resultPill.textContent = '活体未通过 · 已拒绝';
      els.resultPill.className = 'pill err';
    } else if (primary && primary.recognized) {
      els.resultPill.textContent = '命中 · ' + primary.name + ' ' + fmt(primary.matchScore, 3);
      els.resultPill.className = 'pill ok';
    } else {
      els.resultPill.textContent = '未匹配';
      els.resultPill.className = 'pill warn';
    }
    els.summary.textContent = data.summary || '';

    els.faceList.innerHTML = '';
    data.faces.forEach(function (f) {
      var li = document.createElement('li');
      li.className = 'face-item ' + (f.blockedByLiveness ? 'err' : (f.recognized ? 'ok' : 'warn'));
      var title = document.createElement('div');
      title.className = 'face-title';
      var dot = document.createElement('span');
      dot.className = 'dot';
      title.appendChild(dot);
      title.appendChild(document.createTextNode(
        '人脸 ' + (f.index + 1) + ' · 检测得分 ' + fmt(f.score, 2) + ' · ' + Math.round(f.width) + '×' + Math.round(f.height)));
      li.appendChild(title);

      var meta = document.createElement('div');
      meta.className = 'meta';
      var bits = [];
      if (f.liveness !== null && f.liveness !== undefined)
        bits.push('活体 ' + fmt(f.liveness, 3) + (f.livenessPassed ? ' 通过' : ' 未通过'));
      if (f.blockedByLiveness) bits.push('已拒绝（不返回身份）');
      else if (f.recognized) bits.push('命中【' + f.name + '】编号 ' + f.personId + ' 相似度 ' + fmt(f.matchScore, 3));
      else if (f.matches && f.matches.length) bits.push('未匹配（最高 ' + f.matches[0].name + ' ' + fmt(f.matches[0].score, 3) + '）');
      else bits.push('底库为空');
      meta.textContent = bits.join(' · ');
      li.appendChild(meta);

      if (!f.blockedByLiveness && f.matches && f.matches.length) {
        var cands = document.createElement('div');
        cands.className = 'cands';
        cands.innerHTML = 'Top 候选：' + f.matches.map(function (m, i) {
          return (i + 1) + '. ' + escapeHtml(m.name) + ' ' + fmt(m.score, 3);
        }).join(' · ');
        li.appendChild(cands);
      }
      els.faceList.appendChild(li);
    });

    var t = data.timings || {};
    els.timings.textContent = '检测 ' + fmt(t.detectMs, 1) + ' ms · 活体 ' + fmt(t.livenessMs, 1) + ' ms · 特征 ' +
      fmt(t.extractMs, 1) + ' ms · 检索 ' + fmt(t.searchMs, 2) + ' ms · 合计 ' + fmt(t.totalMs, 1) + ' ms · ' +
      (data.device || '') +
      (data.livenessRequested && !data.livenessActive ? ' · 活体未生效' + (data.livenessError ? '：' + data.livenessError : '') : '');
    drawBoxes();
    updateButtons();
  }

  async function runRecognize(blob) {
    if (!blob || state.busy) return;
    state.busy = true;
    updateButtons();
    setPreview(blob, null);
    els.resultPill.textContent = '识别中…';
    els.resultPill.className = 'pill info';
    els.summary.textContent = '正在上传并识别，请稍候…';
    els.faceList.innerHTML = '';
    els.timings.textContent = '';
    setHint('已获取图片，正在上传识别…', '');
    try {
      var fd = new FormData();
      fd.append('file', blob, 'capture.jpg');
      fd.append('liveness', els.chkLive.checked ? '1' : '0');
      var res = await fetch(API_BASE + '/api/recognize', { method: 'POST', body: fd });
      var data = null;
      try { data = await res.json(); } catch (e) { data = null; }
      if (!data) data = { ok: false, error: '服务器返回异常（HTTP ' + res.status + '）' };
      if (!data.ok) throw new Error(data.error || ('HTTP ' + res.status));
      renderResult(data);
      var primary = data.primaryIndex >= 0 ? data.faces[data.primaryIndex] : null;
      if (!data.faces.length) setHint('未检测到人脸：请让人脸完整入镜、正对镜头、光线充足后再试。', 'warn');
      else if (primary && primary.blockedByLiveness) setHint('活体检测未通过：照片 / 屏幕翻拍无法通过，请使用真实人脸。', 'err');
      else setHint(data.summary, primary && primary.recognized ? 'ok' : '');
    } catch (e) {
      els.resultPill.textContent = '识别失败';
      els.resultPill.className = 'pill err';
      els.summary.textContent = '识别失败：' + e.message;
      setHint('识别失败：' + e.message, 'err');
    } finally {
      state.busy = false;
      updateButtons();
    }
  }

  async function shootAndRecognize() {
    if (state.busy || !state.cameraReady) return;
    var blob = await snapshot();
    if (!blob) { setHint('拍照失败，请重试。', 'err'); return; }
    runRecognize(blob);
  }

  /* ---------------- 注册 ---------------- */
  async function doRegister(force) {
    var blob = state.currentBlob;
    if (!blob) { setHint('请先拍照或选择图片。', 'warn'); return; }
    var name = els.nameInput.value.trim();
    if (!name) { setHint('请先填写姓名 / 工号，再点注册。', 'warn'); els.nameInput.focus(); return; }
    if (state.busy) return;
    state.busy = true;
    updateButtons();
    els.resultPill.textContent = '注册中…';
    els.resultPill.className = 'pill info';
    try {
      var fd = new FormData();
      fd.append('file', blob, 'capture.jpg');
      fd.append('name', name);
      fd.append('liveness', els.chkLive.checked ? '1' : '0');
      if (force) fd.append('force', '1');
      var res = await fetch(API_BASE + '/api/register', { method: 'POST', body: fd });
      var data = null;
      try { data = await res.json(); } catch (e) { data = null; }
      if (!data) data = { ok: false, error: '服务器返回异常（HTTP ' + res.status + '）' };
      if (data.needConfirm) {
        state.busy = false;
        updateButtons();
        var ok = window.confirm(data.message + '\n\n点「确定」：仍然作为新人员【' + name + '】注册。\n点「取消」：取消（若要给该人员追加样脸，请把姓名改成同名再注册）。');
        if (ok) await doRegister(true);
        else {
          els.resultPill.textContent = '已取消注册';
          els.resultPill.className = 'pill';
          setHint('已取消注册。', '');
        }
        return;
      }
      if (!data.ok) throw new Error(data.error || ('HTTP ' + res.status));
      els.resultPill.textContent = data.action === 'appended' ? '已追加样脸' : '注册成功';
      els.resultPill.className = 'pill ok';
      setHint(data.message, 'ok');
      els.summary.textContent = (state.currentResult && state.currentResult.summary ? state.currentResult.summary + '\n\n' : '') + data.message;
      await loadGallery();
      await loadHealth();
    } catch (e) {
      els.resultPill.textContent = '注册失败';
      els.resultPill.className = 'pill err';
      setHint('注册失败：' + e.message, 'err');
    } finally {
      state.busy = false;
      updateButtons();
    }
  }

  async function shootAndRegister() {
    if (state.busy || !state.cameraReady) return;
    var name = els.nameInput.value.trim();
    if (!name) { setHint('请先在右侧填写姓名 / 工号，再点「拍照并注册」。', 'warn'); els.nameInput.focus(); return; }
    var blob = await snapshot();
    if (!blob) { setHint('拍照失败，请重试。', 'err'); return; }
    setPreview(blob, null);
    els.faceList.innerHTML = '';
    els.timings.textContent = '';
    els.summary.textContent = '已拍照，正在注册…';
    await doRegister(false);
  }

  /* ---------------- 底库 ---------------- */
  async function loadGallery() {
    try {
      var res = await fetch(API_BASE + '/api/gallery', { cache: 'no-store' });
      var data = await res.json();
      if (!data.ok) throw new Error(data.error || '加载底库失败');
      var g = data.gallery;
      els.galCount.textContent = g.persons + ' 人 / ' + g.embeddings + ' 条';
      setChip(els.chipGallery, '底库：' + g.persons + ' 人 / ' + g.embeddings + ' 条', '');
      els.galleryGrid.innerHTML = '';
      els.galleryEmpty.hidden = data.persons.length > 0;
      data.persons.forEach(function (p) {
        var item = document.createElement('div');
        item.className = 'gal-item';
        var img = document.createElement('img');
        img.alt = p.name;
        img.loading = 'lazy';
        img.src = API_BASE + p.thumb + '?t=' + Date.now();
        img.onerror = function () { img.style.visibility = 'hidden'; };
        var info = document.createElement('div');
        info.className = 'gal-info';
        var nm = document.createElement('div');
        nm.className = 'gal-name';
        nm.textContent = p.name;
        var meta = document.createElement('div');
        meta.className = 'gal-meta';
        meta.textContent = '编号 ' + p.id + ' · ' + p.sampleCount + ' 条特征 · ' + p.createdLocal;
        info.appendChild(nm);
        info.appendChild(meta);
        var del = document.createElement('button');
        del.className = 'gal-del';
        del.type = 'button';
        del.textContent = '删除';
        del.onclick = function () { deletePerson(p); };
        item.appendChild(img);
        item.appendChild(info);
        item.appendChild(del);
        els.galleryGrid.appendChild(item);
      });
    } catch (e) {
      els.galCount.textContent = '加载失败';
    }
  }

  async function deletePerson(p) {
    if (state.busy) return;
    if (!window.confirm('确定从底库删除【' + p.name + '】（编号 ' + p.id + '）吗？删除后其样脸特征与缩略图一并移除。')) return;
    try {
      var res = await fetch(API_BASE + '/api/gallery/' + p.id, { method: 'DELETE' });
      var data = null;
      try { data = await res.json(); } catch (e) { data = null; }
      if (!data || !data.ok) throw new Error((data && data.error) || ('HTTP ' + res.status));
      setHint(data.message, 'ok');
      await loadGallery();
      await loadHealth();
    } catch (e) {
      setHint('删除失败：' + e.message, 'err');
    }
  }

  /* ---------------- 事件绑定 ---------------- */
  function init() {
    els.btnShot.addEventListener('click', shootAndRecognize);
    els.btnShotReg.addEventListener('click', shootAndRegister);
    els.btnSwitch.addEventListener('click', function () {
      if (state.busy || !state.cameraReady) return;
      state.facingMode = state.facingMode === 'user' ? 'environment' : 'user';
      startCamera();
    });
    els.fileInput.addEventListener('change', function () {
      var f = els.fileInput.files && els.fileInput.files[0];
      els.fileInput.value = '';
      if (!f) return;
      if (f.size > 25 * 1024 * 1024) { setHint('图片过大（最多 25 MB）。', 'err'); return; }
      runRecognize(f);
    });
    els.btnRegister.addEventListener('click', function () { doRegister(false); });
    els.chkLive.addEventListener('change', function () {
      if (els.chkLive.checked) setHint('已启用活体检测：照片 / 屏幕翻拍会被拒绝。', '');
      else setHint('本次识别不校验活体（只影响后续拍照/选图识别，关闭后请重新识别）。', 'warn');
    });
    els.btnRefresh.addEventListener('click', function () { loadGallery(); loadHealth(); });
    els.nameInput.addEventListener('keydown', function (e) {
      if (e.key === 'Enter') { e.preventDefault(); doRegister(false); }
    });
    window.addEventListener('resize', function () { drawBoxes(); });
    window.addEventListener('beforeunload', function () {
      stopCamera();
      if (state.previewUrl) URL.revokeObjectURL(state.previewUrl);
    });

    updateButtons();
    loadHealth();
    loadGallery();
    startCamera();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
