const DAY_MS = 24 * 60 * 60 * 1000;
const COHORT_WEEKS = 12;
const TOP_FEATURES = 15;
const TREND_FEATURES = 5;

export const addDays = (day: string, n: number): string =>
  new Date(Date.parse(`${day}T00:00:00Z`) + n * DAY_MS).toISOString().slice(0, 10);

/** Monday on or before the given day. */
export const mondayOf = (day: string): string => {
  const dow = new Date(`${day}T00:00:00Z`).getUTCDay(); // 0 = Sunday
  return addDays(day, -((dow + 6) % 7));
};

interface DayRow {
  day: string;
  dau: number;
  wau: number;
  mau: number;
  launches: number;
}

interface CountRow {
  name: string;
  users: number;
}

interface CohortCell {
  cw: string;
  off: number;
  users: number;
}

interface CohortSize {
  cw: string;
  size: number;
}

export interface Stats {
  empty: boolean;
  asOf: string | null;
  days: DayRow[];
  newUsers: { day: string; users: number }[];
  versionDaily: { day: string; name: string; users: number }[];
  distribution: { mod: CountRow[]; game: CountRow[]; platform: CountRow[] };
  retention: { cohorts: { week: string; size: number; cells: (number | null)[] }[]; weeks: number };
  features: {
    top: { category: string; setting: string; uses: number }[];
    categories: { category: string; uses: number }[];
    trend: { day: string; setting: string; uses: number }[];
  };
  errors: {
    daily: { day: string; sessions: number }[];
    byVersion: CountRow[];
    top: {
      location: string;
      error: string;
      sessions: number;
      lastSeen: string;
      versions: string;
      /** The distinct call stacks seen for this error, most frequent first. */
      stacks: { sessions: number; stack: string }[];
    }[];
    /** Error reports in the range (each distinct error and call stack is reported once per session). */
    total: number;
  };
  optOuts: {
    daily: { day: string; optouts: number }[];
    byVersion: CountRow[];
    total: number;
    /** Opt-outs per 100 users who launched the mod in the range. */
    rate: number | null;
  };
  kpis: {
    dau: number;
    wau: number;
    mau: number;
    stickiness: number | null;
    totalInstalls: number;
    newUsers: number;
    launches: number;
    retentionWeek1: number | null;
    retentionWeek4: number | null;
  };
}

function distributionSql(column: "mod_version" | "game_version" | "platform"): string {
  return `SELECT ${column} AS name, COUNT(DISTINCT install_hash) AS users
          FROM activity WHERE day > date(?1, '-7 days') AND day <= ?1
          GROUP BY ${column} ORDER BY users DESC LIMIT 12`;
}

function buildRetention(asOf: string, size: CohortSize[], cells: CohortCell[]): Stats["retention"] {
  const sizes = new Map(size.map((r) => [r.cw, r.size]));
  const active = new Map(cells.map((r) => [`${r.cw}|${r.off}`, r.users]));
  // Only show complete weeks; the in-progress week would be an empty row.
  const thisWeek = mondayOf(asOf);
  const lastWeek = addDays(thisWeek, addDays(thisWeek, 6) <= asOf ? 0 : -7);

  const cohorts = Array.from({ length: COHORT_WEEKS }, (_, i) => {
    const week = addDays(lastWeek, -7 * (COHORT_WEEKS - 1 - i));
    const total = sizes.get(week) ?? 0;
    const row = Array.from({ length: COHORT_WEEKS }, (_, off) => {
      const start = addDays(week, off * 7);
      const complete = addDays(start, 6) <= asOf;
      if (!complete || total === 0) return null;
      return Math.round(((active.get(`${week}|${off}`) ?? 0) / total) * 1000) / 10;
    });
    return { week, size: total, cells: row };
  });
  return { cohorts, weeks: COHORT_WEEKS };
}

/** Weighted retention across every cohort old enough to have a value at `offset`. */
function weightedRetention(r: Stats["retention"], offset: number): number | null {
  let num = 0;
  let den = 0;
  for (const c of r.cohorts) {
    const v = c.cells[offset];
    if (v === null || c.size === 0) continue;
    num += (v / 100) * c.size;
    den += c.size;
  }
  return den > 0 ? Math.round((num / den) * 1000) / 10 : null;
}

export async function getStats(env: Env, rangeDays: number): Promise<Stats> {
  const db = env.DB;
  const latest = await db.prepare("SELECT MAX(day) AS m, MIN(day) AS f FROM activity").first<{ m: string | null; f: string | null }>();
  const asOf = latest?.m ?? null;
  const first = latest?.f ?? null;

  if (!asOf || !first) {
    return {
      empty: true,
      asOf: null,
      days: [],
      newUsers: [],
      versionDaily: [],
      distribution: { mod: [], game: [], platform: [] },
      retention: { cohorts: [], weeks: COHORT_WEEKS },
      features: { top: [], categories: [], trend: [] },
      optOuts: { daily: [], byVersion: [], total: 0, rate: null },
      errors: { daily: [], byVersion: [], top: [], total: 0 },
      kpis: { dau: 0, wau: 0, mau: 0, stickiness: null, totalInstalls: 0, newUsers: 0, launches: 0, retentionWeek1: null, retentionWeek4: null },
    };
  }

  const start = addDays(asOf, -(rangeDays - 1));
  const thisWeek = mondayOf(asOf);
  const lastCohort = addDays(thisWeek, addDays(thisWeek, 6) <= asOf ? 0 : -7);
  const cohortStart = addDays(lastCohort, -7 * (COHORT_WEEKS - 1));
  const q = (sql: string) => db.prepare(sql);

  // `first` is excluded from "new" counts and cohorts: everyone seen on the first
  // tracked day is indistinguishable from an existing user.
  const [dayRows, newRows, versionRows, mod, game, platform, cohortCells, cohortSizes, installs, top, categories, trend, optOutDaily, optOutVersions, rangeUsers, errorDaily, errorVersions, errorTop, errorStacks] = await db.batch([
    q(`WITH RECURSIVE d(day) AS (SELECT ?1 UNION ALL SELECT date(day, '+1 day') FROM d WHERE day < ?2)
       SELECT d.day AS day,
         (SELECT COUNT(DISTINCT install_hash) FROM activity WHERE day = d.day) AS dau,
         (SELECT COUNT(DISTINCT install_hash) FROM activity WHERE day BETWEEN date(d.day, '-6 days') AND d.day) AS wau,
         (SELECT COUNT(DISTINCT install_hash) FROM activity WHERE day BETWEEN date(d.day, '-29 days') AND d.day) AS mau,
         (SELECT COALESCE(SUM(launches), 0) FROM activity WHERE day = d.day) AS launches
       FROM d ORDER BY d.day`).bind(start, asOf),
    q(`WITH f AS (SELECT install_hash, MIN(day) AS fd FROM activity GROUP BY install_hash)
       SELECT fd AS day, COUNT(*) AS users FROM f WHERE fd >= ?1 AND fd > ?2 GROUP BY fd ORDER BY fd`).bind(start, first),
    q(`SELECT day, mod_version AS name, COUNT(DISTINCT install_hash) AS users
       FROM activity WHERE day >= ?1 GROUP BY day, mod_version ORDER BY day`).bind(start),
    q(distributionSql("mod_version")).bind(asOf),
    q(distributionSql("game_version")).bind(asOf),
    q(distributionSql("platform")).bind(asOf),
    q(`WITH f AS (SELECT install_hash, MIN(day) AS fd FROM activity GROUP BY install_hash),
            c AS (SELECT install_hash, date(fd, '-6 days', 'weekday 1') AS cw FROM f WHERE fd >= ?1 AND fd > ?2),
            w AS (SELECT DISTINCT install_hash, date(day, '-6 days', 'weekday 1') AS aw FROM activity WHERE day >= ?1)
       SELECT c.cw AS cw, CAST((julianday(w.aw) - julianday(c.cw)) / 7 AS INTEGER) AS off, COUNT(*) AS users
       FROM c JOIN w ON w.install_hash = c.install_hash WHERE w.aw >= c.cw GROUP BY c.cw, off`).bind(cohortStart, first),
    q(`WITH f AS (SELECT install_hash, MIN(day) AS fd FROM activity GROUP BY install_hash)
       SELECT date(fd, '-6 days', 'weekday 1') AS cw, COUNT(*) AS size FROM f WHERE fd >= ?1 AND fd > ?2 GROUP BY cw`).bind(cohortStart, first),
    q("SELECT COUNT(DISTINCT install_hash) AS n FROM activity"),
    q(`SELECT category, setting, SUM(uses) AS uses FROM feature_daily WHERE day >= ?1
       GROUP BY category, setting ORDER BY uses DESC LIMIT ${TOP_FEATURES}`).bind(start),
    q(`SELECT category, SUM(uses) AS uses FROM feature_daily WHERE day >= ?1 GROUP BY category ORDER BY uses DESC`).bind(start),
    q(`SELECT day, setting, SUM(uses) AS uses FROM feature_daily
       WHERE day >= ?1 AND (category, setting) IN (
         SELECT category, setting FROM feature_daily WHERE day >= ?1
         GROUP BY category, setting ORDER BY SUM(uses) DESC LIMIT ${TREND_FEATURES})
       GROUP BY day, setting ORDER BY day`).bind(start),
    q("SELECT day, SUM(optouts) AS optouts FROM opt_out_daily WHERE day >= ?1 GROUP BY day ORDER BY day").bind(start),
    q("SELECT mod_version AS name, SUM(optouts) AS users FROM opt_out_daily WHERE day >= ?1 GROUP BY mod_version ORDER BY users DESC").bind(start),
    q("SELECT COUNT(DISTINCT install_hash) AS n FROM activity WHERE day >= ?1").bind(start),
    q("SELECT day, SUM(sessions) AS sessions FROM error_daily WHERE day >= ?1 GROUP BY day ORDER BY day").bind(start),
    q("SELECT mod_version AS name, SUM(sessions) AS users FROM error_daily WHERE day >= ?1 GROUP BY mod_version ORDER BY users DESC").bind(start),
    q(`SELECT location, error, SUM(sessions) AS sessions, MAX(day) AS lastSeen, group_concat(DISTINCT mod_version) AS versions
       FROM error_daily WHERE day >= ?1 GROUP BY location, error ORDER BY sessions DESC, lastSeen DESC LIMIT 25`).bind(start),
    q(`SELECT d.location AS location, d.error AS error, SUM(d.sessions) AS sessions, s.stack AS stack
       FROM error_daily d JOIN error_stack s ON s.stack_hash = d.stack_hash
       WHERE d.day >= ?1 GROUP BY d.location, d.error, d.stack_hash ORDER BY sessions DESC LIMIT 200`).bind(start),
  ]);

  const days = dayRows.results as unknown as DayRow[];
  const newUsers = newRows.results as unknown as { day: string; users: number }[];
  const retention = buildRetention(asOf, cohortSizes.results as unknown as CohortSize[], cohortCells.results as unknown as CohortCell[]);
  const lastDay = days[days.length - 1];
  const optOutDays = optOutDaily.results as unknown as { day: string; optouts: number }[];
  const errorDays = errorDaily.results as unknown as { day: string; sessions: number }[];
  const optOutTotal = optOutDays.reduce((s, r) => s + r.optouts, 0);
  const activeInRange = ((rangeUsers.results[0] as { n: number } | undefined)?.n) ?? 0;

  return {
    empty: false,
    asOf,
    days,
    newUsers,
    versionDaily: versionRows.results as unknown as Stats["versionDaily"],
    distribution: {
      mod: mod.results as unknown as CountRow[],
      game: game.results as unknown as CountRow[],
      platform: platform.results as unknown as CountRow[],
    },
    retention,
    features: {
      top: top.results as unknown as Stats["features"]["top"],
      categories: categories.results as unknown as Stats["features"]["categories"],
      trend: trend.results as unknown as Stats["features"]["trend"],
    },
    errors: {
      daily: errorDays,
      byVersion: errorVersions.results as unknown as CountRow[],
      top: (errorTop.results as unknown as Omit<Stats["errors"]["top"][number], "stacks">[]).map((e) => ({
        ...e,
        stacks: (errorStacks.results as unknown as { location: string; error: string; sessions: number; stack: string }[])
          .filter((s) => s.location === e.location && s.error === e.error)
          .slice(0, 5)
          .map(({ sessions, stack }) => ({ sessions, stack })),
      })),
      total: errorDays.reduce((s, r) => s + r.sessions, 0),
    },
    optOuts: {
      daily: optOutDays,
      byVersion: optOutVersions.results as unknown as CountRow[],
      total: optOutTotal,
      rate: activeInRange > 0 ? Math.round((optOutTotal / activeInRange) * 1000) / 10 : null,
    },
    kpis: {
      dau: lastDay.dau,
      wau: lastDay.wau,
      mau: lastDay.mau,
      stickiness: lastDay.mau > 0 ? Math.round((lastDay.dau / lastDay.mau) * 1000) / 10 : null,
      totalInstalls: ((installs.results[0] as { n: number } | undefined)?.n) ?? 0,
      newUsers: newUsers.reduce((s, r) => s + r.users, 0),
      launches: days.reduce((s, r) => s + r.launches, 0),
      retentionWeek1: weightedRetention(retention, 1),
      retentionWeek4: weightedRetention(retention, 4),
    },
  };
}
