/** Thin client for the Analytics Engine SQL API. Needs CF_ACCOUNT_ID and a CF_API_TOKEN with Account Analytics: Read. */

const PAGE_SIZE = 5000;

async function run<T>(env: Env, query: string): Promise<T[]> {
  const res = await fetch(`${env.CF_API_BASE}/client/v4/accounts/${env.CF_ACCOUNT_ID}/analytics_engine/sql`, {
    method: "POST",
    headers: { Authorization: `Bearer ${env.CF_API_TOKEN}` },
    body: `${query} FORMAT JSON`,
  });
  if (!res.ok) throw new Error(`Analytics Engine query failed: ${res.status} ${await res.text()}`);
  return ((await res.json()) as { data: T[] }).data;
}

/** Runs one query exactly as written, so it should carry its own LIMIT. */
export const queryOnce = run;

/** Pages through every row of a query that has no LIMIT of its own. */
export async function queryAll<T>(env: Env, sql: string): Promise<T[]> {
  const rows: T[] = [];
  for (let offset = 0; ; offset += PAGE_SIZE) {
    const page = await run<T>(env, `${sql} LIMIT ${PAGE_SIZE} OFFSET ${offset}`);
    rows.push(...page);
    if (page.length < PAGE_SIZE) return rows;
  }
}
