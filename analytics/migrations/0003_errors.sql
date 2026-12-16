-- Errors reported by the mod. Each report is an exception type, the innermost mod method that threw, and the
-- call stack as "Type.Method" frames. No messages, paths, arguments, or user identifiers are ever sent, so none
-- are stored.
--
-- The mod sends each distinct (location, error, stack) at most once per session, so `sessions` counts reports
-- rather than raw throws.
--
-- The same stack recurs constantly, so each is stored once in error_stack, keyed by a hash of its text, and
-- error_daily references it.
CREATE TABLE error_daily (
  day         TEXT    NOT NULL, -- YYYY-MM-DD, UTC
  mod_version TEXT    NOT NULL,
  location    TEXT    NOT NULL, -- innermost mod method that threw, "Type.Method"
  error       TEXT    NOT NULL, -- exception type name
  stack_hash  TEXT    NOT NULL, -- error_stack.stack_hash, or '' if no stack was sent
  sessions    INTEGER NOT NULL,
  PRIMARY KEY (day, mod_version, location, error, stack_hash)
) WITHOUT ROWID;

CREATE TABLE error_stack (
  stack_hash TEXT PRIMARY KEY,
  stack      TEXT NOT NULL
) WITHOUT ROWID;
