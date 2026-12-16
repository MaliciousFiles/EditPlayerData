import { queryOnce } from "./ae";

/**
 * What has happened since the last rollup, straight from Analytics Engine. Read-only: nothing here is stored, and
 * it carries no install IDs (launch events are counted, never listed with their ID).
 */
export interface LiveStats {
  generatedAt: string;
  /** Start of the UTC day the totals cover. */
  since: string;
  lastEvent: string | null;
  totals: {
    launches: number;
    newInstalls: number;
    /** Distinct installs that launched today. */
    activeInstalls: number;
    featureUses: number;
    errors: number;
    optOuts: number;
  };
  topFeatures: { category: string; setting: string; uses: number }[];
  /** The latest events of the past 24 hours, newest first. */
  recent: { ts: string; type: string; modVersion: string; platform: string; category: string; setting: string; firstRun: boolean }[];
  /** The latest error reports, newest first. */
  errors: { ts: string; modVersion: string; location: string; error: string; stack: string }[];
}

const RECENT_EVENTS = 40;
const RECENT_ERRORS = 10;
const TOP_FEATURES = 8;

const num = (v: unknown) => Math.round(Number(v) || 0);

/** Analytics Engine returns UTC timestamps like "2026-12-16 02:15:03". */
const iso = (ts: string) => `${ts.replace(" ", "T")}Z`;

export async function getLive(env: Env, now = new Date()): Promise<LiveStats> {
  const day = now.toISOString().slice(0, 10);
  const today = `timestamp >= toDateTime('${day} 00:00:00')`;

  const [totals, installs, features, recent, errors] = await Promise.all([
    queryOnce<Record<string, unknown>>(
      env,
      `SELECT
         sumIf(_sample_interval, blob1 = 'launch') AS launches,
         sumIf(_sample_interval, blob1 = 'launch' AND blob8 = '1') AS first_runs,
         sumIf(_sample_interval, blob1 = 'feature') AS features,
         sumIf(_sample_interval, blob1 = 'error') AS errors,
         sumIf(_sample_interval, blob1 = 'opt_out') AS opt_outs,
         max(timestamp) AS last_event
       FROM editplayerdata_events WHERE ${today} LIMIT 1`,
    ),
    queryOnce<Record<string, unknown>>(
      env,
      `SELECT count(DISTINCT blob5) AS installs FROM editplayerdata_events
       WHERE blob1 = 'launch' AND blob5 != '' AND ${today} LIMIT 1`,
    ),
    queryOnce<{ category: string; setting: string; uses: unknown }>(
      env,
      `SELECT blob6 AS category, blob7 AS setting, SUM(_sample_interval) AS uses
       FROM editplayerdata_events WHERE blob1 = 'feature' AND ${today}
       GROUP BY category, setting ORDER BY uses DESC LIMIT ${TOP_FEATURES}`,
    ),
    queryOnce<Record<string, string>>(
      env,
      `SELECT timestamp, blob1 AS type, blob2 AS mod_version, blob4 AS platform,
              blob6 AS category, blob7 AS setting, blob8 AS first_run
       FROM editplayerdata_events WHERE timestamp > NOW() - INTERVAL '1' DAY
       ORDER BY timestamp DESC LIMIT ${RECENT_EVENTS}`,
    ),
    queryOnce<Record<string, string>>(
      env,
      `SELECT timestamp, blob2 AS mod_version, blob6 AS location, blob7 AS error, blob9 AS stack
       FROM editplayerdata_events WHERE blob1 = 'error'
       ORDER BY timestamp DESC LIMIT ${RECENT_ERRORS}`,
    ),
  ]);

  const t = totals[0] ?? {};
  // With no rows at all, max() comes back as the epoch rather than null.
  const last = typeof t.last_event === "string" && !t.last_event.startsWith("1970") ? iso(t.last_event) : null;

  return {
    generatedAt: now.toISOString(),
    since: `${day}T00:00:00Z`,
    lastEvent: last,
    totals: {
      launches: num(t.launches),
      newInstalls: num(t.first_runs),
      activeInstalls: num(installs[0]?.installs),
      featureUses: num(t.features),
      errors: num(t.errors),
      optOuts: num(t.opt_outs),
    },
    topFeatures: features.map((f) => ({ category: f.category, setting: f.setting, uses: num(f.uses) })),
    recent: recent.map((r) => ({
      ts: iso(r.timestamp),
      type: r.type,
      modVersion: r.mod_version,
      platform: r.platform,
      category: r.category,
      setting: r.setting,
      firstRun: r.first_run === "1",
    })),
    errors: errors.map((r) => ({ ts: iso(r.timestamp), modVersion: r.mod_version, location: r.location, error: r.error, stack: r.stack })),
  };
}
