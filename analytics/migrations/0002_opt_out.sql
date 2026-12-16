-- Daily count of users who opted out of analytics, by the mod version they opted out on.
-- The opt_out event carries no user identifier, so neither does this table.
CREATE TABLE opt_out_daily (
  day         TEXT    NOT NULL, -- YYYY-MM-DD, UTC
  mod_version TEXT    NOT NULL,
  optouts     INTEGER NOT NULL,
  PRIMARY KEY (day, mod_version)
) WITHOUT ROWID;
