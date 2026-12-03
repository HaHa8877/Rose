// Rose 换肤桥 —— Pengu Loader 插件（无界面）
// 两件事：
//   1. 盯住选人阶段，把当前英雄 + 选中的皮肤推给注入器
//      （http://127.0.0.1:47312/?champ=&skin=）。注入器只用 Rose 本地皮肤库
//      （%LOCALAPPDATA%\Rose\skins）建 overlay，然后起 runoverlay。
//   2. 解锁轮播里未拥有皮肤的预览，让玩家能点选。
(function roseSkinBridge() {
  const PUSH = "http://127.0.0.1:47312";
  const TAG = "[RoseSkinBridge]";
  const log = (...a) => console.log(TAG, ...a);

  let championId = 0;
  let skinId = 0;
  let phase = "";

  // ---------- 观察 LCU ----------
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
      const sid = mine && Number(mine.selectedSkinId || 0);
      const champChanged = cid && cid !== championId;
      const skinChanged = sid && sid !== skinId;
      if (champChanged) championId = cid;
      if (skinChanged) skinId = sid;
      if (champChanged || skinChanged) push(championId, skinId);
    } catch (e) { log("session parse fail", e); }
  }

  // 告诉注入器：哪个英雄、哪张皮肤、客户端上显示的名字。
  async function push(cid, sid) {
    if (!cid) return;
    const q = new URLSearchParams({ champ: String(cid) });
    if (sid) q.set("skin", String(sid));
    try {
      const t = await fetch(`${PUSH}/?${q.toString()}`).then((r) => r.text());
      log("push", cid, sid, t);
    } catch (e) { /* injector not up yet */ }
  }

  function onPhase() {
    // 每次阶段变化都重推：注入器按 champ/skin 去重（回 already），
    // 这样即使第一次推的时候注入器还没起来，也能自动补上。
    if (championId && /ChampSelect|FINALIZATION|PLANNING/.test(phase)) push(championId, skinId);
  }

  // ---------- 启动 ----------
  function boot() {
    patchFetch();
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
