-- Upgrades tables created up to version 1.8.25.4 of the package.
-- Creating the index blocks writes to HF_JOB while it runs. On a large table, run this script by hand before the
-- update, and add ONLINE to the end of the first statement if the edition of the database supports it.

CREATE INDEX HF_JOB_STATENAME ON HF_JOB(STATE_NAME);

-- Last on purpose: the package stops upgrading once it finds the version. The row is created with the table, so the
-- table is never empty.
CREATE TABLE HF_SCHEMA (VERSION NOT NULL) AS SELECT CAST (2 AS NUMBER (10)) FROM DUAL;
