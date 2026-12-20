BEGIN;
INSERT INTO identity.roles(code,name,description) VALUES ('DATA_ENTRY','Data Entry','Register and manage customer and supplier entities') ON CONFLICT(code) DO NOTHING;
INSERT INTO identity.permissions(code,name,description) VALUES
 ('ENTITY_MANAGE','Manage business entities','Register, edit and deactivate customers and suppliers'),
 ('ENTITY_FINANCE_VIEW','View entity finance','View balances and transaction history') ON CONFLICT(code) DO NOTHING;
INSERT INTO identity.role_permissions(role_id,permission_id)
 SELECT r.role_id,p.permission_id FROM identity.roles r CROSS JOIN identity.permissions p
 WHERE r.code='DATA_ENTRY' AND p.code IN ('ENTITY_MANAGE','ENTITY_FINANCE_VIEW') ON CONFLICT DO NOTHING;
ALTER TABLE party.business_entities ADD COLUMN IF NOT EXISTS last_activity_at TIMESTAMPTZ;
ALTER TABLE party.business_entities ADD COLUMN IF NOT EXISTS inactive_reason TEXT;
ALTER TABLE party.customer_profiles ADD COLUMN IF NOT EXISTS opening_balance NUMERIC(19,4) NOT NULL DEFAULT 0;
ALTER TABLE party.customer_profiles ADD COLUMN IF NOT EXISTS notes TEXT;
ALTER TABLE party.supplier_profiles ADD COLUMN IF NOT EXISTS opening_balance NUMERIC(19,4) NOT NULL DEFAULT 0;
ALTER TABLE party.supplier_profiles ADD COLUMN IF NOT EXISTS notes TEXT;
CREATE INDEX IF NOT EXISTS ix_entities_search ON party.business_entities(phone, tax_number, entity_code);
CREATE TABLE IF NOT EXISTS party.business_rules (rule_key VARCHAR(80) PRIMARY KEY, numeric_value NUMERIC(19,4) NOT NULL, updated_at TIMESTAMPTZ NOT NULL DEFAULT now());
INSERT INTO party.business_rules(rule_key,numeric_value) VALUES ('ENTITY_INACTIVITY_MONTHS',6) ON CONFLICT(rule_key) DO NOTHING;
CREATE OR REPLACE FUNCTION party.deactivate_stale_entities() RETURNS INTEGER LANGUAGE plpgsql AS $$
DECLARE changed INTEGER;
BEGIN
 UPDATE party.business_entities SET status='INACTIVE', inactive_reason='No meaningful activity', updated_at=now()
 WHERE status='ACTIVE' AND COALESCE(last_activity_at,created_at) < now() - make_interval(months => (SELECT numeric_value::integer FROM party.business_rules WHERE rule_key='ENTITY_INACTIVITY_MONTHS'));
 GET DIAGNOSTICS changed = ROW_COUNT; RETURN changed;
END $$;
COMMIT;
