ALTER TABLE queries ADD COLUMN age_min INTEGER CHECK(age_min IS NULL OR age_min BETWEEN 0 AND 130);
ALTER TABLE queries ADD COLUMN age_max INTEGER CHECK(age_max IS NULL OR age_max BETWEEN 0 AND 130);
ALTER TABLE queries ADD COLUMN study_type INTEGER REFERENCES types;
ALTER TABLE queries ADD COLUMN study_staff INTEGER REFERENCES staff;
ALTER TABLE queries ADD COLUMN study_role INTEGER REFERENCES roles;
CREATE INDEX IF NOT EXISTS participation_query ON participation(intervention_id,staff_id,role_id);
CREATE INDEX IF NOT EXISTS intervention_type_query ON intervention_types(intervention_id,type_id);
PRAGMA user_version=3;
