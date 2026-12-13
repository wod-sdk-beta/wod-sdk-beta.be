-- 001-data-protection-keys — drops the key table. Every key is lost, so every cookie, token and capability protected by
-- this ring stops unprotecting; roll back only to retire the ring.

DROP TABLE IF EXISTS {{schema}}.data_protection_keys;
