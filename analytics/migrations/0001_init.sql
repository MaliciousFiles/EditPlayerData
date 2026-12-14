-- One row per (UTC day, install, version, platform) that launched the mod.
-- install_hash is a keyed hash of the mod's install UUID, never the raw UUID.
-- Powers DAU/WAU/MAU, new users, version adoption, and retention via
-- MIN(day) per install_hash.
CREATE TABLE activity (
  day          TEXT    NOT NULL, -- YYYY-MM-DD, UTC
  install_hash TEXT    NOT NULL,
  mod_version  TEXT    NOT NULL,
  game_version TEXT    NOT NULL,
  platform     TEXT    NOT NULL,
  launches     INTEGER NOT NULL,
  first_run    INTEGER NOT NULL, -- 1 if the mod flagged a launch this day as its first
  PRIMARY KEY (day, install_hash, mod_version, game_version, platform)
) WITHOUT ROWID;

CREATE INDEX activity_install ON activity (install_hash, day);

-- Aggregate feature usage. Carries no user identifier at all.
CREATE TABLE feature_daily (
  day         TEXT    NOT NULL,
  category    TEXT    NOT NULL,
  setting     TEXT    NOT NULL,
  mod_version TEXT    NOT NULL,
  uses        INTEGER NOT NULL,
  PRIMARY KEY (day, category, setting, mod_version)
) WITHOUT ROWID;
