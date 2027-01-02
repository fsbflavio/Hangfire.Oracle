CREATE SEQUENCE HF_JOB_ID_SEQ START WITH 1 MAXVALUE 9999999999999999999999999999 MINVALUE 1 NOCYCLE CACHE 20 NOORDER;
CREATE SEQUENCE HF_SEQUENCE START WITH 1 MAXVALUE 9999999999999999999999999999 MINVALUE 1 NOCYCLE CACHE 20 NOORDER;

-- ----------------------------
-- Table structure for `Job`
-- ----------------------------

CREATE TABLE HF_JOB (ID                NUMBER (10)
                         ,STATE_ID          NUMBER (10)
                         ,STATE_NAME        NVARCHAR2 (20)
                         ,INVOCATION_DATA   NCLOB
                         ,ARGUMENTS         NCLOB
                         ,CREATED_AT        TIMESTAMP (4)
                         ,EXPIRE_AT         TIMESTAMP (4))
LOB (INVOCATION_DATA) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOB (ARGUMENTS) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_JOB ADD CONSTRAINT HF_JOB_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Counter`
-- ----------------------------

CREATE TABLE HF_COUNTER (ID          NUMBER (10)
                             ,KEY         NVARCHAR2 (255)
                             ,VALUE       NUMBER (10)
                             ,EXPIRE_AT   TIMESTAMP (4))
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_COUNTER ADD CONSTRAINT HF_COUNTER_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Aggregated Counter`
-- ----------------------------

CREATE TABLE HF_AGGREGATED_COUNTER (ID          NUMBER (10)
                                        ,KEY         NVARCHAR2 (255)
                                        ,VALUE       NUMBER (10)
                                        ,EXPIRE_AT   TIMESTAMP (4))
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_AGGREGATED_COUNTER ADD CONSTRAINT HF_AGGREGATED_COUNTER_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_AGGREGATED_COUNTER ADD CONSTRAINT HF_AGGREGATED_COUNTER_KEY UNIQUE (KEY) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `DistributedLock`
-- ----------------------------

-- Versions up to 1.8.21.1 do not fill or renew EXPIRE_AT, so the default gives their locks a longer fixed lease.
CREATE TABLE HF_DISTRIBUTED_LOCK ("RESOURCE" NVARCHAR2 (100)
                                      ,CREATED_AT   TIMESTAMP (4)
                                      ,OWNER_ID     NVARCHAR2 (100)
                                      ,EXPIRE_AT    TIMESTAMP (4) DEFAULT SYS_EXTRACT_UTC (SYSTIMESTAMP) + INTERVAL '5' MINUTE NOT NULL)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_DISTRIBUTED_LOCK ADD CONSTRAINT HF_DISTRIBUTED_LOCK_RESOURCE UNIQUE ("RESOURCE") USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Hash`
-- ----------------------------

CREATE TABLE HF_HASH (ID          NUMBER (10)
                          ,KEY         NVARCHAR2 (255)
                          ,VALUE       NCLOB
                          ,EXPIRE_AT   TIMESTAMP (4)
                          ,FIELD       NVARCHAR2 (40))
LOB (VALUE) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_HASH ADD CONSTRAINT HF_HASH_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_HASH ADD CONSTRAINT HF_HASH_KEYFIELD UNIQUE (KEY,FIELD) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `JobParameter`
-- ----------------------------

CREATE TABLE HF_JOB_PARAMETER (ID       NUMBER (10)
                                   ,NAME     NVARCHAR2 (40)
                                   ,VALUE    NCLOB
                                   ,JOB_ID   NUMBER (10))
LOB (VALUE) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_JOB_PARAMETER ADD CONSTRAINT HF_JOB_PARAMETER_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_JOB_PARAMETER ADD CONSTRAINT FK_JOB_PARAMETER_JOB FOREIGN KEY (JOB_ID) REFERENCES HF_JOB (ID) ON DELETE CASCADE ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `JobQueue`
-- ----------------------------

CREATE TABLE HF_JOB_QUEUE (ID            NUMBER (10)
                               ,JOB_ID        NUMBER (10)
                               ,QUEUE         NVARCHAR2 (50)
                               ,FETCHED_AT    TIMESTAMP (4)
                               ,FETCH_TOKEN   NVARCHAR2 (36))
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_JOB_QUEUE ADD CONSTRAINT HF_JOB_QUEUE_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_JOB_QUEUE ADD CONSTRAINT FK_JOB_QUEUE_JOB FOREIGN KEY (JOB_ID) REFERENCES HF_JOB (ID) ON DELETE CASCADE ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `JobState`
-- ----------------------------

CREATE TABLE HF_JOB_STATE (ID           NUMBER (10)
                               ,JOB_ID       NUMBER (10)
                               ,NAME         NVARCHAR2 (20)
                               ,REASON       NVARCHAR2 (100)
                               ,CREATED_AT   TIMESTAMP (4)
                               ,DATA         NCLOB)
LOB (DATA) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_JOB_STATE ADD CONSTRAINT HF_JOB_STATE_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_JOB_STATE ADD CONSTRAINT FK_JOB_STATE_JOB FOREIGN KEY (JOB_ID) REFERENCES HF_JOB (ID) ON DELETE CASCADE ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Server`
-- ----------------------------

CREATE TABLE HF_SERVER (ID NVARCHAR2 (100), DATA NCLOB, LAST_HEART_BEAT TIMESTAMP (4))
LOB (DATA) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_SERVER ADD CONSTRAINT HF_SERVER_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Set`
-- ----------------------------

CREATE TABLE HF_SET (ID          NUMBER (10)
                         ,KEY         NVARCHAR2 (255)
                         ,VALUE       NVARCHAR2 (255)
                         ,SCORE       FLOAT (126)
                         ,EXPIRE_AT   TIMESTAMP (4))
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_SET ADD CONSTRAINT HF_SET_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;
ALTER TABLE HF_SET ADD CONSTRAINT HF_SET_KEYVALUE UNIQUE (KEY,VALUE) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `List`
-- ----------------------------

CREATE TABLE HF_LIST (ID          NUMBER (10)
                          ,KEY         NVARCHAR2 (255)
                          ,VALUE       NCLOB
                          ,EXPIRE_AT   TIMESTAMP (4))
LOB (VALUE) STORE AS BASICFILE
   (ENABLE STORAGE IN ROW
    CHUNK 8192
    RETENTION
    NOCACHE LOGGING)
LOGGING
NOCOMPRESS
NOCACHE
NOPARALLEL
MONITORING;

ALTER TABLE HF_LIST ADD CONSTRAINT HF_LIST_PK PRIMARY KEY (ID) USING INDEX ENABLE VALIDATE;

-- ----------------------------
-- Table structure for `Schema`
-- ----------------------------

-- The row is created with the table, so it does not depend on a commit.
CREATE TABLE HF_SCHEMA (VERSION NOT NULL) AS SELECT CAST (2 AS NUMBER (10)) FROM DUAL;
