(() => {
  const PALETTE = ["#7c8cff", "#34d3a0", "#f5a524", "#ff6b8a", "#4cc9f0", "#b388ff", "#a3e635", "#fb923c"];
  const OTHER = "#4b5266";
  const GRID = "rgba(255,255,255,0.06)";
  const MUTED = "#8890a4";

  Chart.defaults.color = MUTED;
  Chart.defaults.font.family = getComputedStyle(document.body).fontFamily;
  Chart.defaults.font.size = 12;
  Chart.defaults.borderColor = GRID;
  Chart.defaults.maintainAspectRatio = false;
  Chart.defaults.plugins.legend.labels.usePointStyle = true;
  Chart.defaults.plugins.legend.labels.boxWidth = 8;
  Chart.defaults.plugins.legend.labels.boxHeight = 8;
  Chart.defaults.plugins.tooltip.backgroundColor = "#0b0d13";
  Chart.defaults.plugins.tooltip.borderColor = "#262c3a";
  Chart.defaults.plugins.tooltip.borderWidth = 1;
  Chart.defaults.plugins.tooltip.padding = 10;
  Chart.defaults.plugins.tooltip.titleColor = "#e8eaf0";
  Chart.defaults.plugins.tooltip.boxPadding = 4;
  Chart.defaults.interaction = { mode: "index", intersect: false };

  const $ = (id) => document.getElementById(id);
  const num = new Intl.NumberFormat();
  const fmtDay = (d, opts = { month: "short", day: "numeric" }) =>
    new Date(`${d}T00:00:00Z`).toLocaleDateString(undefined, { ...opts, timeZone: "UTC" });
  const alpha = (hex, a) => {
    const n = parseInt(hex.slice(1), 16);
    return `rgba(${n >> 16},${(n >> 8) & 255},${n & 255},${a})`;
  };

  const charts = {};
  function draw(id, config) {
    charts[id]?.destroy();
    const canvas = $(id);
    canvas.parentElement.querySelector(".empty-chart")?.remove();
    charts[id] = new Chart(canvas, config);
  }
  function placeholder(id, text = "No data in this range") {
    charts[id]?.destroy();
    delete charts[id];
    const canvas = $(id);
    canvas.parentElement.querySelector(".empty-chart")?.remove();
    const el = document.createElement("div");
    el.className = "empty-chart";
    el.textContent = text;
    canvas.parentElement.append(el);
  }

  const baseScales = (extra = {}) => ({
    x: {
      grid: { display: false },
      ticks: { maxTicksLimit: 8, maxRotation: 0, callback(v) { return fmtDay(this.getLabelForValue(v)); } },
    },
    y: { beginAtZero: true, border: { display: false }, ticks: { maxTicksLimit: 6, precision: 0 }, ...extra },
  });
  const dayTitle = (items) => fmtDay(items[0].label, { weekday: "short", month: "short", day: "numeric", year: "numeric" });

  // Sort "1.10.0" above "1.9.0".
  const cmpVersion = (a, b) => {
    const pa = a.split(/[^0-9]+/).filter(Boolean).map(Number);
    const pb = b.split(/[^0-9]+/).filter(Boolean).map(Number);
    for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
      const d = (pb[i] ?? 0) - (pa[i] ?? 0);
      if (d) return d;
    }
    return 0;
  };

  function renderKpis(s) {
    const k = s.kpis;
    const pct = (v) => (v === null ? "–" : `${v}%`);
    const items = [
      ["Daily active", num.format(k.dau), `${fmtDay(s.asOf)}`],
      ["Weekly active", num.format(k.wau), "trailing 7 days"],
      ["Monthly active", num.format(k.mau), "trailing 30 days"],
      ["Stickiness", pct(k.stickiness), "DAU / MAU"],
      ["New users", num.format(k.newUsers), `${num.format(k.launches)} launches · ${num.format(k.totalInstalls)} installs total`],
      ["Week‑1 retention", pct(k.retentionWeek1), `week‑4: ${pct(k.retentionWeek4)}`],
    ];
    $("kpis").replaceChildren(
      ...items.map(([label, value, hint]) => {
        const el = document.createElement("div");
        el.className = "kpi";
        el.innerHTML = '<div class="label"></div><div class="value"></div><div class="hint"></div>';
        el.children[0].textContent = label;
        el.children[1].textContent = value;
        el.children[2].textContent = hint;
        return el;
      }),
    );
  }

  function renderActive(s) {
    const labels = s.days.map((d) => d.day);
    const line = (label, key, color, fill) => ({
      label, data: s.days.map((d) => d[key]), borderColor: color, backgroundColor: alpha(color, 0.12),
      fill, tension: 0.3, borderWidth: 2, pointRadius: 0, pointHoverRadius: 4,
    });
    draw("c-active", {
      type: "line",
      data: { labels, datasets: [line("Monthly", "mau", PALETTE[5], false), line("Weekly", "wau", PALETTE[1], false), line("Daily", "dau", PALETTE[0], true)] },
      options: { scales: baseScales(), plugins: { legend: { align: "end" }, tooltip: { callbacks: { title: dayTitle } } } },
    });
  }

  function renderNew(s) {
    const labels = s.days.map((d) => d.day);
    const fresh = new Map(s.newUsers.map((r) => [r.day, r.users]));
    const newData = labels.map((d) => fresh.get(d) ?? 0);
    const returning = s.days.map((d, i) => Math.max(0, d.dau - newData[i]));
    draw("c-new", {
      type: "bar",
      data: {
        labels,
        datasets: [
          { label: "Returning", data: returning, backgroundColor: alpha(PALETTE[0], 0.55), borderRadius: 2, stack: "u" },
          { label: "New", data: newData, backgroundColor: PALETTE[1], borderRadius: 2, stack: "u" },
        ],
      },
      options: {
        scales: { ...baseScales(), x: { ...baseScales().x, stacked: true }, y: { ...baseScales().y, stacked: true } },
        plugins: { legend: { align: "end" }, tooltip: { callbacks: { title: dayTitle } } },
        datasets: { bar: { barPercentage: 1, categoryPercentage: 0.9 } },
      },
    });
  }

  let versionMode = "count";
  function renderVersions(s) {
    const labels = s.days.map((d) => d.day);
    const totals = new Map();
    for (const r of s.versionDaily) totals.set(r.name, (totals.get(r.name) ?? 0) + r.users);
    const names = [...totals.keys()].sort(cmpVersion);
    const shown = names.slice(0, PALETTE.length - 1);
    const rest = new Set(names.slice(shown.length));

    const byDay = new Map();
    for (const r of s.versionDaily) {
      const key = rest.has(r.name) ? "Other" : r.name;
      const m = byDay.get(r.day) ?? new Map();
      m.set(key, (m.get(key) ?? 0) + r.users);
      byDay.set(r.day, m);
    }
    const series = rest.size ? [...shown, "Other"] : shown;
    const share = versionMode === "share";
    const datasets = series.map((name, i) => {
      const color = name === "Other" ? OTHER : PALETTE[i];
      return {
        label: name,
        data: labels.map((d) => {
          const m = byDay.get(d);
          const v = m?.get(name) ?? 0;
          if (!share) return v;
          const sum = m ? [...m.values()].reduce((a, b) => a + b, 0) : 0;
          return sum ? Math.round((v / sum) * 1000) / 10 : 0;
        }),
        borderColor: color, backgroundColor: alpha(color, 0.5), fill: true, tension: 0.25, borderWidth: 1.5, pointRadius: 0, pointHoverRadius: 3,
      };
    });
    if (!series.length) return placeholder("c-versions");
    draw("c-versions", {
      type: "line",
      data: { labels, datasets },
      options: {
        scales: {
          x: baseScales().x,
          y: { stacked: true, beginAtZero: true, max: share ? 100 : undefined, border: { display: false }, ticks: { maxTicksLimit: 6, callback: (v) => (share ? `${v}%` : v) } },
        },
        plugins: {
          legend: { align: "end" },
          tooltip: { callbacks: { title: dayTitle, label: (c) => ` ${c.dataset.label}: ${c.parsed.y}${share ? "%" : ""}` } },
        },
      },
    });
  }

  function hbar(id, rows, color, labelOf = (r) => r.name, valueOf = (r) => r.users) {
    if (!rows.length) return placeholder(id);
    const total = rows.reduce((a, r) => a + valueOf(r), 0);
    draw(id, {
      type: "bar",
      data: { labels: rows.map(labelOf), datasets: [{ data: rows.map(valueOf), backgroundColor: color, borderRadius: 4, barPercentage: 0.7 }] },
      options: {
        indexAxis: "y",
        interaction: { mode: "nearest", intersect: true },
        scales: {
          x: { beginAtZero: true, border: { display: false }, ticks: { maxTicksLimit: 5, precision: 0 } },
          y: { grid: { display: false }, ticks: { autoSkip: false, callback(v) { const t = this.getLabelForValue(v); return t.length > 26 ? `${t.slice(0, 25)}…` : t; } } },
        },
        plugins: { legend: { display: false }, tooltip: { callbacks: { label: (c) => ` ${num.format(c.parsed.x)} (${Math.round((c.parsed.x / total) * 100)}%)` } } },
      },
    });
  }

  function doughnut(id, rows, labelOf = (r) => r.name, valueOf = (r) => r.users) {
    if (!rows.length) return placeholder(id);
    draw(id, {
      type: "doughnut",
      data: {
        labels: rows.map(labelOf),
        datasets: [{ data: rows.map(valueOf), backgroundColor: rows.map((_, i) => PALETTE[i % PALETTE.length]), borderColor: "#11141b", borderWidth: 3, hoverOffset: 4 }],
      },
      options: {
        cutout: "66%",
        interaction: { mode: "nearest", intersect: true },
        plugins: {
          legend: { position: "right", labels: { padding: 12 } },
          tooltip: {
            callbacks: {
              label: (c) => {
                const total = c.dataset.data.reduce((a, b) => a + b, 0);
                return ` ${num.format(c.parsed)} (${Math.round((c.parsed / total) * 100)}%)`;
              },
            },
          },
        },
      },
    });
  }

  function renderHeat(s) {
    const table = $("heat");
    const { cohorts, weeks } = s.retention;
    const head = document.createElement("tr");
    head.append(document.createElement("th"));
    for (let i = 0; i < weeks; i++) {
      const th = document.createElement("th");
      th.textContent = i === 0 ? "Wk 0" : `Wk ${i}`;
      head.append(th);
    }
    const rows = cohorts.map((c) => {
      const tr = document.createElement("tr");
      const lbl = document.createElement("td");
      lbl.className = "lbl";
      lbl.textContent = fmtDay(c.week);
      const small = document.createElement("small");
      small.textContent = `${num.format(c.size)} users`;
      lbl.append(small);
      tr.append(lbl);
      c.cells.forEach((v) => {
        const td = document.createElement("td");
        if (v === null) td.className = "none";
        else {
          td.textContent = `${Math.round(v)}%`;
          td.style.background = alpha(PALETTE[0], 0.08 + (Math.min(v, 100) / 100) * 0.85);
        }
        tr.append(td);
      });
      return tr;
    });
    table.replaceChildren(head, ...rows);
  }

  function renderTrend(s) {
    const settings = [...new Set(s.features.trend.map((r) => r.setting))];
    if (!settings.length) return placeholder("c-trend");
    const labels = s.days.map((d) => d.day);
    const byKey = new Map(s.features.trend.map((r) => [`${r.setting}|${r.day}`, r.uses]));
    // keep the legend in ranking order
    const order = s.features.top.map((r) => r.setting);
    settings.sort((a, b) => order.indexOf(a) - order.indexOf(b));
    draw("c-trend", {
      type: "line",
      data: {
        labels,
        datasets: settings.map((name, i) => ({
          label: name, data: labels.map((d) => byKey.get(`${name}|${d}`) ?? 0),
          borderColor: PALETTE[i], backgroundColor: PALETTE[i], tension: 0.3, borderWidth: 2, pointRadius: 0, pointHoverRadius: 4,
        })),
      },
      options: { scales: baseScales(), plugins: { legend: { position: "bottom" }, tooltip: { callbacks: { title: dayTitle } } } },
    });
  }

  function renderOptOuts(s) {
    const { daily, byVersion, total, rate } = s.optOuts;
    $("optout-sub").textContent = total
      ? `${num.format(total)} in this range${rate === null ? "" : ` · ${rate} per 100 active users`}`
      : "Users who turned analytics off, per day";

    if (!total) {
      placeholder("c-optout", "No opt-outs in this range");
      placeholder("c-optout-ver", "No opt-outs in this range");
      return;
    }
    const labels = s.days.map((d) => d.day);
    const byDay = new Map(daily.map((r) => [r.day, r.optouts]));
    draw("c-optout", {
      type: "bar",
      data: { labels, datasets: [{ label: "Opt-outs", data: labels.map((d) => byDay.get(d) ?? 0), backgroundColor: PALETTE[3], borderRadius: 2 }] },
      options: {
        scales: baseScales(),
        plugins: { legend: { display: false }, tooltip: { callbacks: { title: dayTitle } } },
        datasets: { bar: { barPercentage: 1, categoryPercentage: 0.9 } },
      },
    });
    hbar("c-optout-ver", [...byVersion].sort((a, b) => cmpVersion(a.name, b.name)), PALETTE[3]);
  }

  function renderErrors(s) {
    const { daily, byVersion, top, total } = s.errors;
    $("error-sub").textContent = total
      ? `${num.format(total)} error reports in this range`
      : "Error reports from the mod's code, per day";

    const table = $("errors-table");
    if (!total) {
      placeholder("c-errors", "No errors in this range");
      placeholder("c-errors-ver", "No errors in this range");
      const td = document.createElement("td");
      td.className = "tbl-empty";
      td.textContent = "No errors reported in this range.";
      td.colSpan = 5;
      table.replaceChildren(document.createElement("tr"));
      table.firstChild.append(td);
      return;
    }

    const labels = s.days.map((d) => d.day);
    const byDay = new Map(daily.map((r) => [r.day, r.sessions]));
    draw("c-errors", {
      type: "bar",
      data: { labels, datasets: [{ label: "Sessions", data: labels.map((d) => byDay.get(d) ?? 0), backgroundColor: PALETTE[2], borderRadius: 2 }] },
      options: {
        scales: baseScales(),
        plugins: { legend: { display: false }, tooltip: { callbacks: { title: dayTitle } } },
        datasets: { bar: { barPercentage: 1, categoryPercentage: 0.9 } },
      },
    });
    hbar("c-errors-ver", [...byVersion].sort((a, b) => cmpVersion(a.name, b.name)), PALETTE[2]);

    const cell = (text, cls) => {
      const td = document.createElement("td");
      if (cls) td.className = cls;
      td.textContent = text;
      return td;
    };
    const head = document.createElement("tr");
    for (const [label, cls] of [["Location", ""], ["Exception", ""], ["Reports", "num"], ["Last seen", ""], ["Versions", ""]]) {
      const th = document.createElement("th");
      th.textContent = label;
      if (cls) th.className = cls;
      head.append(th);
    }
    const rows = top.flatMap((r, i) => {
      const tr = document.createElement("tr");
      const loc = cell("");
      const caret = document.createElement("span");
      caret.className = "caret";
      const code = document.createElement("code");
      code.textContent = r.location;
      loc.append(caret, code);
      tr.append(loc, cell(r.error, "err"), cell(num.format(r.sessions), "num"), cell(fmtDay(r.lastSeen)), cell((r.versions ?? "").split(",").sort(cmpVersion).join(", "), "muted"));
      if (!r.stacks.length) return [tr];

      // The stacks sit in a second row that the first row toggles; the top error starts open.
      const detail = document.createElement("tr");
      detail.className = "stacks";
      const td = document.createElement("td");
      td.colSpan = 5;
      for (const s of r.stacks) {
        const label = document.createElement("div");
        label.className = "stack-label";
        label.textContent = `Latest example · ${num.format(s.sessions)} ${s.sessions === 1 ? "report" : "reports"}`;
        const pre = document.createElement("pre");
        pre.textContent = s.stack;
        td.append(label, pre);
      }
      detail.append(td);

      const setOpen = (open) => {
        detail.hidden = !open;
        caret.textContent = open ? "▾" : "▸";
      };
      tr.className = "toggle";
      tr.addEventListener("click", () => setOpen(detail.hidden));
      setOpen(i === 0);
      return [tr, detail];
    });
    table.replaceChildren(head, ...rows);
  }

  let current = null;
  function render(s) {
    current = s;
    $("empty").hidden = !s.empty;
    $("kpis").hidden = s.empty;
    document.querySelector(".grid").hidden = s.empty;
    $("asof").textContent = s.empty ? "No data yet" : `Data through ${fmtDay(s.asOf, { month: "long", day: "numeric", year: "numeric" })} (UTC)`;
    if (s.empty) return;

    renderKpis(s);
    renderActive(s);
    renderNew(s);
    renderVersions(s);
    hbar("c-modnow", [...s.distribution.mod].sort((a, b) => cmpVersion(a.name, b.name)), PALETTE[0]);
    renderHeat(s);
    hbar("c-top", s.features.top, PALETTE[1], (r) => r.setting, (r) => r.uses);
    renderTrend(s);
    doughnut("c-cat", s.features.categories, (r) => r.category, (r) => r.uses);
    doughnut("c-platform", s.distribution.platform);
    doughnut("c-game", s.distribution.game);
    renderOptOuts(s);
    renderErrors(s);
  }

  async function load(days) {
    $("error").hidden = true;
    try {
      const res = await fetch(`/api/stats?days=${days}`);
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      render(await res.json());
    } catch (e) {
      $("error").hidden = false;
      $("error").className = "notice err";
      $("error").textContent = `Couldn't load stats (${e.message}).`;
    }
  }

  $("range").addEventListener("click", (e) => {
    const btn = e.target.closest("button");
    if (!btn) return;
    for (const b of $("range").children) b.classList.toggle("on", b === btn);
    load(btn.dataset.days);
  });
  $("vmode").addEventListener("click", (e) => {
    const btn = e.target.closest("button");
    if (!btn) return;
    versionMode = btn.dataset.mode;
    for (const b of $("vmode").children) b.classList.toggle("on", b === btn);
    if (current && !current.empty) renderVersions(current);
  });

  // ---- Live: events straight from Analytics Engine that the nightly rollup hasn't reached yet ----
  const LIVE_POLL_MS = 15000;
  let liveTimer = null;

  const make = (tag, cls, text) => {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    if (text !== undefined) el.textContent = text;
    return el;
  };

  const ago = (iso) => {
    const s = Math.max(0, Math.round((Date.now() - Date.parse(iso)) / 1000));
    if (s < 5) return "just now";
    if (s < 60) return `${s}s ago`;
    if (s < 3600) return `${Math.floor(s / 60)}m ago`;
    if (s < 86400) return `${Math.floor(s / 3600)}h ago`;
    return `${Math.floor(s / 86400)}d ago`;
  };

  function eventDetail(e) {
    switch (e.type) {
      case "launch": return e.firstRun ? "New install" : "Launch";
      case "feature": return `${e.category} › ${e.setting}`;
      case "error": return `${e.setting || "Error"} in ${e.category || "unknown"}`;
      case "opt_out": return "Turned analytics off";
      default: return [e.category, e.setting].filter(Boolean).join(" › ");
    }
  }

  function renderLive(d) {
    $("live-error").hidden = true;
    $("live-sub").textContent =
      `Today (UTC), straight from Analytics Engine, so the charts below don't include it yet. Updated ${new Date().toLocaleTimeString()}` +
      (d.lastEvent ? ` · last event ${ago(d.lastEvent)}` : " · no events yet today") + ".";

    const t = d.totals;
    const stats = [["Launches", t.launches], ["Active installs", t.activeInstalls], ["New installs", t.newInstalls], ["Setting edits", t.featureUses], ["Errors", t.errors], ["Opt-outs", t.optOuts]];
    $("live-stats").replaceChildren(...stats.map(([label, value]) => {
      const card = make("div", "kpi");
      card.append(make("div", "label", label), make("div", "value", num.format(value)));
      return card;
    }));

    const head = make("tr");
    for (const label of ["When", "Type", "Version", "Platform", "Detail"]) head.append(make("th", "", label));
    const rows = d.recent.map((e) => {
      const tr = make("tr");
      const type = make("td");
      type.append(make("span", `badge ${e.type}`, e.type.replace("_", "-")));
      tr.append(make("td", "muted", ago(e.ts)), type, make("td", "", e.modVersion), make("td", "muted", e.platform), make("td", "", eventDetail(e)));
      return tr;
    });
    if (!rows.length) {
      const td = make("td", "tbl-empty", "No events in the last 24 hours.");
      td.colSpan = 5;
      const tr = make("tr");
      tr.append(td);
      rows.push(tr);
    }
    $("live-events").replaceChildren(head, ...rows);

    $("live-features").replaceChildren(...(d.topFeatures.length
      ? d.topFeatures.map((f) => {
          const row = make("div", "live-row");
          row.append(make("span", "", `${f.category} › ${f.setting}`), make("span", "", num.format(f.uses)));
          return row;
        })
      : [make("div", "live-empty", "No settings edited today.")]));

    $("live-errors").replaceChildren(...(d.errors.length
      ? d.errors.map((e) => {
          const box = make("details");
          const summary = make("summary");
          summary.append(make("span", "badge error", "error"), make("span", "", e.error || "Error"), make("code", "muted", e.location), make("span", "when", `${ago(e.ts)} · v${e.modVersion}`));
          box.append(summary, make("pre", "", e.stack));
          return box;
        })
      : [make("div", "live-empty", "No errors reported.")]));
  }

  async function loadLive() {
    try {
      const res = await fetch("/api/live", { cache: "no-store" });
      if (!res.ok) throw new Error(res.status === 429 ? "rate limited, wait a moment" : `HTTP ${res.status}`);
      renderLive(await res.json());
    } catch (e) {
      $("live-error").hidden = false;
      $("live-error").textContent = `Couldn't load live data (${e.message}).`;
    }
  }

  function setLive(on) {
    $("live-toggle").classList.toggle("on", on);
    $("live-toggle").setAttribute("aria-pressed", String(on));
    $("live").hidden = !on;

    clearInterval(liveTimer);
    liveTimer = null;
    if (on) {
      loadLive();
      // No point polling a tab nobody is looking at.
      liveTimer = setInterval(() => { if (!document.hidden) loadLive(); }, LIVE_POLL_MS);
    }

    const url = new URL(location.href);
    if (on) url.searchParams.set("live", "1");
    else url.searchParams.delete("live");
    history.replaceState(null, "", url);
  }

  $("live-toggle").addEventListener("click", () => setLive(!$("live-toggle").classList.contains("on")));
  $("live-refresh").addEventListener("click", loadLive);

  load(90);
  if (new URLSearchParams(location.search).get("live") === "1") setLive(true);
})();
