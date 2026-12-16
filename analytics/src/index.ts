import { parseReport, scrub } from "./errors";
import { getLive } from "./live";
import { runRollup } from "./rollup";
import { getStats } from "./stats";

const MAX_BODY_BYTES = 64 * 1024;
const MAX_EVENTS_PER_BATCH = 50;
const MAX_FIELD_LENGTH = 64;
const MAX_STACK_LENGTH = 4096;
const MAX_DERIVED_LENGTH = 200;
const MAX_INDEX_BYTES = 96;

const EVENT_NAME_RE = /^[a-z][a-z0-9_]{0,31}$/;
const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * One row in the `editplayerdata_events` dataset.
 *
 * blob1  event            "launch", "feature", or any other snake_case name the mod sends
 * blob2  modVersion
 * blob3  gameVersion
 * blob4  platform
 * blob5  installId        launch only; always "" for every other event
 * blob6  category         optional; for errors, derived from the report: the mod method that threw
 * blob7  setting          optional (setting name, never its value); for errors, the exception type
 * blob8  firstRun         launch only; "1" | "0"
 * blob9  stack            error only; the full report (exception, message, frames), scrubbed of user paths
 * index1 sampling key     installId for launch, else setting name (or event name)
 */

interface Context {
  modVersion: string;
  gameVersion: string;
  platform: string;
}

interface AnalyticsEvent {
  type: string;
  installId: string;
  category: string;
  setting: string;
  stack: string;
  firstRun: boolean;
}

class ValidationError extends Error {}

const json = (body: unknown, status = 200) => Response.json(body, { status });
const encoder = new TextEncoder();

function isRecord(v: unknown): v is Record<string, unknown> {
  return typeof v === "object" && v !== null && !Array.isArray(v);
}

/** Trim and truncate; non-strings become the fallback. */
function clean(v: unknown, fallback = "", max = MAX_FIELD_LENGTH): string {
  if (typeof v !== "string") return fallback;
  const s = v.trim().slice(0, max);
  return s.length > 0 ? s : fallback;
}

/** Index keys are limited to 96 bytes, which multibyte text can exceed. */
function indexKey(preferred: string, fallback: string): string {
  return preferred && encoder.encode(preferred).length <= MAX_INDEX_BYTES ? preferred : fallback;
}

function parseEvent(raw: unknown): AnalyticsEvent {
  if (!isRecord(raw)) throw new ValidationError("event is not an object");

  const type = clean(raw.type);
  if (!EVENT_NAME_RE.test(type)) throw new ValidationError("invalid event type");

  const event: AnalyticsEvent = {
    type,
    installId: "",
    category: clean(raw.category),
    setting: clean(raw.setting),
    stack: type === "error" ? scrub(clean(raw.stack, "", MAX_STACK_LENGTH)) : "",
    firstRun: false,
  };

  if (type === "launch") {
    const installId = clean(raw.installId);
    if (!UUID_RE.test(installId)) throw new ValidationError("launch has invalid installId");

    event.installId = installId.toLowerCase();
    event.firstRun = raw.firstRun === true;
  } else if (type === "feature" && !event.setting) {
    throw new ValidationError("feature has no setting");
  } else if (type === "error") {
    if (!event.stack) throw new ValidationError("error has no stack");

    // The exception type and throwing method are read from the report, not trusted from the client.
    const report = parseReport(event.stack);
    event.setting = report.error.slice(0, MAX_DERIVED_LENGTH);
    event.category = report.location.slice(0, MAX_DERIVED_LENGTH);
  }

  return event;
}

function writeEvent(env: Env, ctx: Context, e: AnalyticsEvent): void {
  env.EVENTS.writeDataPoint({
    indexes: [e.type === "launch" ? e.installId : indexKey(e.setting, e.type)],
    blobs: [
      e.type,
      ctx.modVersion,
      ctx.gameVersion,
      ctx.platform,
      e.type === "launch" ? e.installId : "",
      e.category,
      e.setting,
      e.type === "launch" ? (e.firstRun ? "1" : "0") : "",
      e.stack,
    ],
  });
}

async function handleIngest(request: Request, env: Env): Promise<Response> {
  const declared = Number(request.headers.get("content-length") ?? "0");
  if (declared > MAX_BODY_BYTES) return json({ error: "payload too large" }, 413);

  const ip = request.headers.get("cf-connecting-ip") ?? "unknown";
  const { success } = await env.INGEST_LIMITER.limit({ key: ip });
  if (!success) return json({ error: "rate limited" }, 429);

  const text = await request.text();
  if (text.length > MAX_BODY_BYTES) return json({ error: "payload too large" }, 413);

  try {
    const body: unknown = JSON.parse(text);
    if (!isRecord(body)) throw new ValidationError("body must be an object");
    if (!Array.isArray(body.events) || body.events.length > MAX_EVENTS_PER_BATCH) {
      throw new ValidationError(`events must be an array of at most ${MAX_EVENTS_PER_BATCH}`);
    }

    const context = {
      modVersion: clean(body.modVersion, "unknown"),
      gameVersion: clean(body.gameVersion, "unknown"),
      platform: clean(body.platform, "unknown").toLowerCase(),
    };

    const rejections: string[] = [];
    let accepted = 0;

    for (const raw of body.events) {
      try {
        writeEvent(env, context, parseEvent(raw));
        accepted++;
      } catch (e) {
        if (!(e instanceof ValidationError)) throw e;
        rejections.push(e.message);
      }
    }

    if (rejections.length > 0) {
      console.warn(
        JSON.stringify({
          message: "events rejected",
          rejected: rejections.length,
          reasons: [...new Set(rejections)],
          modVersion: context.modVersion,
          gameVersion: context.gameVersion,
          platform: context.platform,
        }),
      );
    }
    return json({ accepted, rejected: rejections.length });
  } catch (e) {
    if (e instanceof ValidationError || e instanceof SyntaxError) {
      console.warn(JSON.stringify({ message: "batch rejected", reason: e.message }));
      return json({ error: e.message }, 400);
    }
    console.error(JSON.stringify({ message: "ingest failed", error: e instanceof Error ? e.message : String(e) }));
    return json({ error: "internal error" }, 500);
  }
}

export default {
  async fetch(request, env): Promise<Response> {
    const { pathname } = new URL(request.url);

    if (pathname === "/v1/events") {
      if (request.method !== "POST") return json({ error: "method not allowed" }, 405);
      return handleIngest(request, env);
    }

    if (pathname === "/api/live") {
      if (request.method !== "GET") return json({ error: "method not allowed" }, 405);

      // Each call fans out to several Analytics Engine API requests, so keep one client from spending the
      // token's quota, which the nightly rollup also depends on.
      const ip = request.headers.get("cf-connecting-ip") ?? "unknown";
      const { success } = await env.LIVE_LIMITER.limit({ key: ip });
      if (!success) return json({ error: "rate limited" }, 429);

      try {
        return Response.json(await getLive(env), { headers: { "Cache-Control": "no-store", "X-Robots-Tag": "noindex" } });
      } catch (e) {
        console.error(JSON.stringify({ message: "live query failed", error: e instanceof Error ? e.message : String(e) }));
        return json({ error: "live data unavailable" }, 502);
      }
    }

    if (pathname === "/api/stats") {
      if (request.method !== "GET") return json({ error: "method not allowed" }, 405);
      const requested = Number(new URL(request.url).searchParams.get("days") ?? "90");
      const days = Number.isFinite(requested) ? Math.min(Math.max(Math.trunc(requested), 7), 730) : 90;
      const stats = await getStats(env, days);
      return Response.json(stats, { headers: { "Cache-Control": "private, max-age=300", "X-Robots-Tag": "noindex"  } });
    }

    return json({ error: "not found" }, 404);
  },

  async scheduled(controller, env, ctx): Promise<void> {
    ctx.waitUntil(
      runRollup(env, new Date(controller.scheduledTime)).catch((e) => {
        console.error(JSON.stringify({ message: "rollup failed", error: e instanceof Error ? e.message : String(e) }));
        throw e;
      }),
    );
  },
} satisfies ExportedHandler<Env>;
