const DAY_MS = 24 * 60 * 60 * 1000;
const PAGE_SIZE = 5000;
const BATCH_SIZE = 100;
// Re-roll recent days each run so a missed run or late data self-heals.
const LOOKBACK_DAYS = 2;

interface LaunchRow {
  install_id: string;
  mod_version: string;
  game_version: string;
  platform: string;
  launches: number | string;
  first_runs: number | string;
}

interface FeatureRow {
  category: string;
  setting: string;
  mod_version: string;
  uses: number | string;
}

interface ErrorRow {
  location: string;
  error: string;
  stack: string;
  mod_version: string;
  sessions: number | string;
}

interface OptOutRow {
  mod_version: string;
  optouts: number | string;
}

async function hashInstallId(id: string, secret: string): Promise<string> {
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const sig = await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(id));
  return [...new Uint8Array(sig)]
    .slice(0, 16)
    .map((b) => b.toString(16).padStart(2, "0"))
    .join("");
}

/** Short content hash used as the key for a stored stack. */
async function hashStack(stack: string): Promise<string> {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(stack));
  return [...new Uint8Array(digest)]
    .slice(0, 8)
    .map((b) => b.toString(16).padStart(2, "0"))
    .join("");
}

async function queryAll<T>(env: Env, sql: string): Promise<T[]> {
  const url = `${env.CF_API_BASE}/client/v4/accounts/${env.CF_ACCOUNT_ID}/analytics_engine/sql`;
  const rows: T[] = [];

  for (let offset = 0; ; offset += PAGE_SIZE) {
    const res = await fetch(url, {
      method: "POST",
      headers: { Authorization: `Bearer ${env.CF_API_TOKEN}` },
      body: `${sql} LIMIT ${PAGE_SIZE} OFFSET ${offset} FORMAT JSON`,
    });
    if (!res.ok) throw new Error(`Analytics Engine query failed: ${res.status} ${await res.text()}`);
    const page = (await res.json()) as { data: T[] };
    rows.push(...page.data);
    if (page.data.length < PAGE_SIZE) return rows;
  }
}

/** Idempotent: upserts mean re-running a day overwrites rather than double counts. */
export async function rollupDay(
  env: Env,
  day: Date,
): Promise<{ day: string; activity: number; features: number; optOuts: number; errors: number }> {
  const fmt = (d: Date) => d.toISOString().slice(0, 19).replace("T", " ");
  const dayKey = day.toISOString().slice(0, 10); // D1 can't bind a Date
  const window = `timestamp >= toDateTime('${fmt(day)}') AND timestamp < toDateTime('${fmt(new Date(day.getTime() + DAY_MS))}')`;

  const launches = await queryAll<LaunchRow>(
    env,
    `SELECT blob5 AS install_id, blob2 AS mod_version, blob3 AS game_version, blob4 AS platform,
            SUM(_sample_interval) AS launches,
            SUM(if(blob8 = '1', _sample_interval, 0)) AS first_runs
     FROM editplayerdata_events
     WHERE blob1 = 'launch' AND blob5 != '' AND ${window}
     GROUP BY install_id, mod_version, game_version, platform
     ORDER BY install_id, mod_version, game_version, platform`,
  );

  const features = await queryAll<FeatureRow>(
    env,
    `SELECT blob6 AS category, blob7 AS setting, blob2 AS mod_version,
            SUM(_sample_interval) AS uses
     FROM editplayerdata_events
     WHERE blob1 = 'feature' AND ${window}
     GROUP BY category, setting, mod_version
     ORDER BY category, setting, mod_version`,
  );

  const optOuts = await queryAll<OptOutRow>(
    env,
    `SELECT blob2 AS mod_version, SUM(_sample_interval) AS optouts
     FROM editplayerdata_events
     WHERE blob1 = 'opt_out' AND ${window}
     GROUP BY mod_version
     ORDER BY mod_version`,
  );

  const errors = await queryAll<ErrorRow>(
    env,
    `SELECT blob6 AS location, blob7 AS error, blob9 AS stack, blob2 AS mod_version,
            SUM(_sample_interval) AS sessions
     FROM editplayerdata_events
     WHERE blob1 = 'error' AND ${window}
     GROUP BY location, error, stack, mod_version
     ORDER BY location, error, stack, mod_version`,
  );

  const upsertError = env.DB.prepare(
    `INSERT INTO error_daily (day, mod_version, location, error, stack_hash, sessions)
     VALUES (?, ?, ?, ?, ?, ?)
     ON CONFLICT (day, mod_version, location, error, stack_hash)
     DO UPDATE SET sessions = excluded.sessions`,
  );
  const insertStack = env.DB.prepare("INSERT OR IGNORE INTO error_stack (stack_hash, stack) VALUES (?, ?)");

  const upsertOptOut = env.DB.prepare(
    `INSERT INTO opt_out_daily (day, mod_version, optouts)
     VALUES (?, ?, ?)
     ON CONFLICT (day, mod_version)
     DO UPDATE SET optouts = excluded.optouts`,
  );

  const upsertActivity = env.DB.prepare(
    `INSERT INTO activity (day, install_hash, mod_version, game_version, platform, launches, first_run)
     VALUES (?, ?, ?, ?, ?, ?, ?)
     ON CONFLICT (day, install_hash, mod_version, game_version, platform)
     DO UPDATE SET launches = excluded.launches, first_run = excluded.first_run`,
  );
  const upsertFeature = env.DB.prepare(
    `INSERT INTO feature_daily (day, category, setting, mod_version, uses)
     VALUES (?, ?, ?, ?, ?)
     ON CONFLICT (day, category, setting, mod_version)
     DO UPDATE SET uses = excluded.uses`,
  );

  const statements: D1PreparedStatement[] = [];
  for (const r of launches) {
    const hash = await hashInstallId(r.install_id, env.ID_HASH_SECRET);
    statements.push(
      upsertActivity.bind(dayKey, hash, r.mod_version, r.game_version, r.platform, Math.round(Number(r.launches)), Number(r.first_runs) > 0 ? 1 : 0),
    );
  }
  for (const r of features) {
    statements.push(upsertFeature.bind(dayKey, r.category, r.setting, r.mod_version, Math.round(Number(r.uses))));
  }

  for (const r of optOuts) {
    statements.push(upsertOptOut.bind(dayKey, r.mod_version, Math.round(Number(r.optouts))));
  }

  for (const r of errors) {
    // Rows from before stacks existed (or a client that sent none) have an empty stack.
    const stackHash = r.stack ? await hashStack(r.stack) : "";
    if (stackHash) statements.push(insertStack.bind(stackHash, r.stack));
    statements.push(upsertError.bind(dayKey, r.mod_version, r.location, r.error, stackHash, Math.round(Number(r.sessions))));
  }

  for (let i = 0; i < statements.length; i += BATCH_SIZE) {
    await env.DB.batch(statements.slice(i, i + BATCH_SIZE));
  }

  return { day: dayKey, activity: launches.length, features: features.length, optOuts: optOuts.length, errors: errors.length };
}

export async function runRollup(env: Env, now: Date): Promise<void> {
  const today = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
  const days = Array.from({ length: LOOKBACK_DAYS },
      (_, i) => new Date(today - (LOOKBACK_DAYS - i) * DAY_MS));

  for (const day of days) {
    const result = await rollupDay(env, day);
    console.log(JSON.stringify({ message: "rollup complete", ...result }));
  }
}
