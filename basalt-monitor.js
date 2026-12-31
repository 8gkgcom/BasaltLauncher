// Only injected into BasaltLauncher's own WebView. The engine owns the DOM,
// translations, request inspector, state stream and log stream.
(() => {
  "use strict";
  if (window !== window.top) return;
  try {
    if (!localStorage.getItem("basalt-lang")) localStorage.setItem("basalt-lang", "zh");
  } catch (_) {}

  document.addEventListener("DOMContentLoaded", () => {
    const main = document.getElementById("view-console");
    const tabs = document.getElementById("tabs");
    const body = main?.querySelector(".panel > .body");
    const hero = main?.querySelector(".hero");
    if (!main || !tabs || !body || !hero) return;

    // Short windows normally put the whole tab strip below several screens
    // of charts. Keep the engine's own buttons, badges and filters in reach.
    const style = document.createElement("style");
    style.textContent = `
      #launcher-cache {
        flex: none; display: flex; flex-wrap: wrap; gap: 4px 20px;
        padding: 10px 0; border-bottom: 1px solid var(--line-soft);
        color: var(--fg-2); font-size: 12px;
      }
      #launcher-cache span { white-space: nowrap; }
      #launcher-cache b { color: var(--fg); font: 500 12px var(--font-mono); }
      #launcher-overview { display: none; }
      @media (max-height: 820px), (max-width: 1180px) {
        body { height: auto; min-height: 100vh; }
        #view-console > .panel { display: contents; }
        #view-console .panel > .tabs {
          order: -1; position: sticky; top: 0; z-index: 10;
          flex: none; background: var(--bg); gap: 8px; overflow-x: auto;
        }
        #view-console #tabs { flex: none; }
        #view-console #tabs button:first-child { margin-left: 0; }
        #view-console .tabs em { display: inline; }
        #view-console .panel > .body { flex: none; height: max(280px, calc(100vh - 104px)); }
        #view-console > .hero { flex: none; }
        #launcher-overview { display: block; flex: none; color: var(--accent); font-size: var(--fs-ui); }
        #foot-console { position: sticky; bottom: 0; }
      }
      @media (max-width: 760px) {
        #foot-console { gap: 10px; }
        #totals { display: block; max-width: 80%; overflow-x: auto; }
        #p-req .rq table :is(td,th):nth-child(4) { display: table-cell; }
        #log > div { grid-template-columns: 62px 8ch minmax(0,1fr); }
        #log u { display: block; }
      }
      #view-requests .mon-side div:nth-child(n+5) { display: grid; }
    `;
    document.head.append(style);
    const overview = document.createElement("button");
    overview.type = "button";
    overview.id = "launcher-overview";
    overview.textContent = "概览";
    overview.onclick = () => window.scrollTo(0, 0);
    tabs.before(overview);

    // Preserve the launcher's cache summary without a second metrics poll.
    const cache = document.createElement("div");
    cache.id = "launcher-cache";
    const fields = ["暂存对话", "占用内存", "累计淘汰", "内存不足拒存", "最近请求前缀复用"].map(label => {
      const row = document.createElement("span");
      const value = document.createElement("b");
      row.append(label + " ", value);
      cache.append(row);
      return value;
    });
    hero.before(cache);
    function updateCache() {
      if (document.hidden || main.hidden || typeof BTBar === "undefined") return;
      const data = BTBar.snapshot?.();
      const up = data?.live && !["unloaded", "asleep", "loading", "failed"].includes(data.live.state);
      const c = up ? data.conversation || {} : {};
      const r = up && data.requests?.[0];
      const bytes = Number.isFinite(c.bytes) ? (c.bytes / 1073741824).toFixed(2) + " GiB" : null;
      const reuse = r && r.prompt_tokens > 0 && Number.isFinite(r.reused)
        ? (100 * r.reused / r.prompt_tokens).toFixed(1) + "%" : null;
      [c.parked, bytes, c.evictions, c.refused, reuse].forEach((item, index) => {
        const text = String(item ?? "—");
        if (fields[index].textContent !== text) fields[index].textContent = text;
      });
    }
    updateCache();
    const clock = setInterval(updateCache, 1000);
    window.addEventListener("pagehide", () => clearInterval(clock), { once: true });
    document.addEventListener("visibilitychange", updateCache);

    // Desktop shortcuts and web navigation share one shell. Wait for the first
    // state snapshot if the engine has not rendered its tab buttons yet.
    const bridge = window.chrome?.webview;
    if (!bridge) return;
    let initialized = false, last = "", pending = "", detail = "req";
    const reveal = () => requestAnimationFrame(() => {
      if (!main.hidden && overview.offsetWidth) body.scrollIntoView({block: "center"});
    });
    function reconcile() {
      if (!initialized) return;
      const api = main.hidden;
      const button = tabs.querySelector('[aria-selected="true"]');
      if (pending) {
        if (api !== (pending === "api")) return;
        if (!api) {
          const wanted = pending === "hw" ? "hw" : detail;
          const target = tabs.querySelector('[data-t="' + wanted + '"]');
          if (!target) return;
          if (button !== target) target.click();
          if (pending === "hw" || wanted !== "req") reveal();
          else window.scrollTo(0, 0);
        } else window.scrollTo(0, 0);
        last = pending;
        pending = "";
        return;
      }
      if (!api && !button) return;
      const group = api ? "api" : button.dataset.t === "hw" ? "hw" : "req";
      if (group === "req") detail = button.dataset.t;
      if (last !== group) {
        last = group;
        bridge.postMessage(group);
      }
    }
    const selection = new MutationObserver(reconcile);
    selection.observe(main, {attributes: true, attributeFilter: ["hidden"]});
    selection.observe(tabs, {childList: true, subtree: true, attributes: true, attributeFilter: ["aria-selected"]});
    tabs.addEventListener("click", event => { if (!pending && event.target.closest("button[data-t]")) reveal(); }, true);
    document.getElementById("ticker")?.addEventListener("click", reveal);
    bridge.addEventListener("message", event => {
      if (!["req","api","hw"].includes(event.data)) return;
      initialized = true;
      pending = event.data;
      const view = pending === "api" ? "requests" : "console";
      if (main.hidden !== (view === "requests")) document.querySelector('a[data-view="' + view + '"]')?.click();
      reconcile();
    });
    bridge.postMessage("ready");
  }, {once: true});
})();
