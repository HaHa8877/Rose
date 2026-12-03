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
  // Rose keeps forcing the client back to the base skin, so the session's
  // selectedSkinId is almost always 0. Whatever the player clicks in the
  // carousel therefore only shows up in the PUT we see on the way out; remember
  // it and keep pushing it for as long as champion select lasts.
  let userPick = 0;

  function isBaseSkin(sid) {
    return !sid || sid % 1000 === 0;
  }

  // ---------- 观察 LCU ----------
  function patchFetch() {
    if (window.__roseSkinPatched) return;
    window.__roseSkinPatched = true;
    const orig = window.fetch;
    window.fetch = async function (input, init) {
      try {
        const url = typeof input === "string" ? input : (input && input.url) || "";
        const method = String((init && init.method) || (input && input.method) || "GET").toUpperCase();
        if (method !== "GET" && url.includes("/lol-champ-select/v1/session") && url.includes("selection")) {
          const body = init && init.body;
          if (body) {
            const m = /"selectedSkinId"\s*:\s*(\d+)/.exec(String(body));
            if (m) {
              const picked = Number(m[1]);
              if (!isBaseSkin(picked) && picked !== userPick) {
                userPick = picked;
                log("player picked", championId, picked);
                push(championId, picked, "click");
              }
            }
          }
        }
      } catch (e) { /* ignore */ }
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
      if (champChanged) {
        championId = cid;
        userPick = 0;                      // new champion, new selection
      }
      if (!isBaseSkin(sid) && sid !== skinId) {
        skinId = sid;
        userPick = sid;                    // the client kept our pick: trust it
      }
      // While the client shows the base skin, the pick we saw on the way out is
      // still what the player wants, so push that instead of 0.
      const target = isBaseSkin(skinId) ? userPick : skinId;
      if (champChanged || target !== skinId || (!isBaseSkin(userPick) && sid !== userPick)) {
        push(championId, target || 0, "session");
      }
    } catch (e) { log("session parse fail", e); }
  }

  // 告诉注入器：哪个英雄、哪张皮肤、客户端上显示的名字。
  async function push(cid, sid, src) {
    if (!cid) return;
    const q = new URLSearchParams({ champ: String(cid) });
    if (sid) q.set("skin", String(sid));
    if (src) q.set("src", src);
    try {
      const t = await fetch(`${PUSH}/?${q.toString()}`).then((r) => r.text());
      log("push", cid, sid, t);
    } catch (e) { /* injector not up yet */ }
  }

  function onPhase() {
    // 每次阶段变化都重推：注入器按 champ/skin 去重（回 already），
    // 这样即使第一次推的时候注入器还没起来，也能自动补上。
    if (championId && /ChampSelect|FINALIZATION|PLANNING/.test(phase)) push(championId, skinId, "phase");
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
