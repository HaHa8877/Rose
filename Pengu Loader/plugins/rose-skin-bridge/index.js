// Rose 换肤桥 —— Pengu Loader 插件（无界面）
// 只做一件事：盯住选人阶段，把当前英雄 id 推给 Rose 目录里的注入器
// （http://127.0.0.1:47312/?champ=<id>）。注入器自己从 Rose 的 historic.json
// 取皮肤、建 overlay 并起 runoverlay，所以这里不需要任何 UI，也不需要 LCU 凭据。
(function roseSkinBridge() {
  const PUSH = "http://127.0.0.1:47312";
  const TAG = "[RoseSkinBridge]";
  const log = (...a) => console.log(TAG, ...a);

  let championId = 0;
  let phase = "";

  // ---------- 观察 LCU 会话，拿到当前英雄 ----------
  function patchFetch() {
    if (window.__roseSkinPatched) return;
    window.__roseSkinPatched = true;
    const orig = window.fetch;
    window.fetch = async function (input, init) {
      const res = await orig.apply(this, arguments);
      try {
        const url = typeof input === "string" ? input : (input && input.url) || "";
        if (url.includes("/lol-champ-select/v1/session")) {
          res.clone().json().then(onSession).catch(() => {});
        } else if (url.includes("/lol-gameflow/v1/gameflow-phase")) {
          res.clone().json().then((p) => { phase = String(p || ""); onPhase(); }).catch(() => {});
        } else if (url.includes("/lol-champ-select/v1/skin-carousel-skins")) {
          // 解锁未拥有皮肤的预览（让轮播里能看到并点选）
          return new Response(res.clone().then((r) => unlock(r)), {
            status: res.status, statusText: res.statusText, headers: res.headers,
          });
        }
      } catch (e) { /* ignore */ }
      return res;
    };
  }

  async function unlock(r) {
    try {
      const data = await r.json();
      const arr = Array.isArray(data) ? data : [];
      for (const s of arr) {
        if (s && s.ownership) s.ownership.owned = true;
        if (s && s.purchaseable === false) s.purchaseable = true;
      }
      return new Response(JSON.stringify(arr), {
        status: r.status, headers: { "Content-Type": "application/json" },
      });
    } catch {
      return r;
    }
  }

  function onSession(s) {
    try {
      const me = s.localPlayerCellId;
      const mine = (s.myTeam || []).find((c) => c.cellId === me) || (s.myTeam || [])[0];
      const cid = mine && Number(mine.championId || 0);
      if (cid && cid !== championId) {
        championId = cid;
        pushChampion(championId);
      }
    } catch (e) { log("session parse fail", e); }
  }

  // 告诉注入器这局是哪个英雄。注入器自己解析皮肤，不需要客户端凭据。
  function pushChampion(cid) {
    if (!cid) return;
    try {
      fetch(`${PUSH}/?champ=${cid}`)
        .then((r) => r.text())
        .then((t) => log("push", cid, t))
        .catch(() => {});
    } catch (e) { /* injector not up yet */ }
  }

  function onPhase() {
    // 每次阶段变化都重推一次：注入器按 champ 去重（回 already），
    // 这样即使第一次推的时候注入器还没起来，也能自动补上。
    if (championId && /ChampSelect|FINALIZATION|PLANNING/.test(phase)) pushChampion(championId);
  }

  // ---------- 启动 ----------
  function boot() {
    patchFetch();
    // 轮询：不依赖任何内部事件。除了阶段，还自己拉一次选人会话——
    // 客户端的选人界面不一定每轮都请求 session，靠拦截会漏掉。
    setInterval(async () => {
      try {
        const r = await fetch("/lol-gameflow/v1/gameflow-phase").then((x) => x.json());
        phase = String(r || "");
        onPhase();
      } catch { }
      try {
        const s = await fetch("/lol-champ-select/v1/session").then((x) => (x.ok ? x.json() : null));
        if (s) onSession(s);
      } catch { }
    }, 2000);
    log("ready");
  }

  if (document.body) boot();
  else document.addEventListener("DOMContentLoaded", boot);
})();
