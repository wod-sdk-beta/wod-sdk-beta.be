-- 001-data-protection-keys — the Data Protection key ring, one row per stored element.
--
-- PostgresXmlRepository reads every row in `id` order and inserts one row per key, revocation or other element the key
-- manager stores; every value it sends is a parameter. `xml` is the element exactly as the key manager gave it,
-- unformatted; it is unencrypted unless the host sets KeyManagementOptions.XmlEncryptor, so restrict access to the table.
-- `friendly_name` is unique: the store inserts with ON CONFLICT DO NOTHING, so a repeated name keeps the first row and
-- two hosts storing at once never fail. A host may rename the table (`DataProtection:Postgres:TableName`); its broker
-- then rewrites the bare table name below before the engine reads it.

CREATE TABLE IF NOT EXISTS {{schema}}.data_protection_keys (
    id            BIGINT GENERATED ALWAYS AS IDENTITY,
    friendly_name TEXT        NOT NULL,
    xml           TEXT        NOT NULL,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),

    CONSTRAINT pk_data_protection_keys PRIMARY KEY (id),
    CONSTRAINT uq_data_protection_keys_friendly_name UNIQUE (friendly_name)
);
