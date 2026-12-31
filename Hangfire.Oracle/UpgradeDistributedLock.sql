-- Upgrades HF_DISTRIBUTED_LOCK tables created up to version 1.8.21.1.
-- The columns come last on purpose: this package cannot lock without them, so it never runs without the constraint.

DELETE FROM HF_DISTRIBUTED_LOCK
 WHERE ROWID IN (SELECT RID
                   FROM (SELECT ROWID AS RID
                               ,ROW_NUMBER () OVER (PARTITION BY "RESOURCE" ORDER BY CREATED_AT DESC NULLS LAST, ROWID) AS RN
                           FROM HF_DISTRIBUTED_LOCK)
                  WHERE RN > 1);

ALTER TABLE HF_DISTRIBUTED_LOCK ADD CONSTRAINT HF_DISTRIBUTED_LOCK_RESOURCE UNIQUE ("RESOURCE") USING INDEX ENABLE VALIDATE;

-- Versions up to 1.8.21.1 do not fill or renew EXPIRE_AT, so the default gives their locks a longer fixed lease.
ALTER TABLE HF_DISTRIBUTED_LOCK ADD (OWNER_ID NVARCHAR2 (100)
                                    ,EXPIRE_AT TIMESTAMP (4) DEFAULT SYS_EXTRACT_UTC (SYSTIMESTAMP) + INTERVAL '5' MINUTE NOT NULL);
