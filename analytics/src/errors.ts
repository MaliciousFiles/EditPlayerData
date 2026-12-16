/**
 * An error report is one text in the familiar .NET shape:
 *
 *   System.Text.Json.JsonException: The JSON value could not be converted. Path: $.x
 *      at System.Text.Json.ThrowHelper.ThrowJsonException
 *      at EditPlayerData.UI.NumberPlayerDataSetting.DeserializeSelf:312
 *
 * The first line is the exception type and message; each later line is a frame, innermost first, with a line
 * number where the mod's debug symbols had one. Everything the dashboard groups by (the exception type, the mod
 * method that threw) is derived from that text rather than sent separately.
 */

/** Frames in this namespace are the mod's own code. */
const MOD_NAMESPACE = "EditPlayerData.";

/**
 * The mod scrubs these before sending; this is a second pass for anything that slips through. Blanks the
 * account name in home directories and file names inside the mod's folder (whatever the user typed on export).
 */
const SCRUB_RULES: [RegExp, string][] = [
  [/([A-Za-z]:[\\/]+[Uu]sers[\\/]+)[^\\/:*?"<>|]+/g, "$1<user>"],
  [/(\/(?:[Uu]sers|home)\/)[^/\s:]+/g, "$1<user>"],
  [/(EditPlayerData[\\/]+)[^\\/:*?"<>|]+?(\.json)/gi, "$1<file>$2"],
];

export function scrub(text: string): string {
  return SCRUB_RULES.reduce((s, [pattern, replacement]) => s.replace(pattern, replacement), text);
}

export interface ParsedReport {
  /** Exception type, e.g. "System.Text.Json.JsonException". */
  error: string;
  /** The innermost frame in the mod's own code, falling back to the innermost frame. */
  location: string;
  /** Frame names, innermost first, without line numbers. */
  frames: string[];
}

export function parseReport(report: string): ParsedReport {
  const lines = report.split("\n");
  const error = /^[^\s:]+/.exec(lines[0] ?? "")?.[0] ?? "Unknown";
  const frames = lines
    .slice(1)
    .map((l) => l.trim())
    .filter((l) => l.startsWith("at "))
    .map((l) => l.slice(3).replace(/:\d+$/, ""));
  const location = frames.find((f) => f.startsWith(MOD_NAMESPACE)) ?? frames[0] ?? "unknown";
  return { error, location, frames };
}

/**
 * Identifies "the same error" regardless of the message (which often varies) or line numbers (which shift
 * between mod versions): the exception type plus the call path.
 */
export async function fingerprint(report: ParsedReport): Promise<string> {
  const text = `${report.error}\n${report.frames.join("\n")}`;
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(digest)]
    .slice(0, 8)
    .map((b) => b.toString(16).padStart(2, "0"))
    .join("");
}
