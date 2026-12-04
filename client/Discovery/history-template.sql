-- Empty Codex thread history schema, migrations 1 through 9.
CREATE TABLE _sqlx_migrations (
    version BIGINT PRIMARY KEY,
    description TEXT NOT NULL,
    installed_on TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    success BOOLEAN NOT NULL,
    checksum BLOB NOT NULL,
    execution_time BIGINT NOT NULL
);
CREATE TABLE thread_turns (
    thread_id TEXT NOT NULL,
    turn_id TEXT NOT NULL,
    rollout_ordinal INTEGER NOT NULL,
    status TEXT NOT NULL,
    error_json TEXT,
    started_at INTEGER,
    completed_at INTEGER,
    duration_ms INTEGER,
    first_user_item_id TEXT,
    final_agent_item_id TEXT, rollout_byte_offset INTEGER, rollout_end_ordinal INTEGER, rollout_end_byte_offset INTEGER, root_turn_id TEXT,
    PRIMARY KEY (thread_id, turn_id)
);
CREATE UNIQUE INDEX idx_thread_turns_page
    ON thread_turns(thread_id, rollout_ordinal);
CREATE TABLE thread_items (
    thread_id TEXT NOT NULL,
    turn_id TEXT NOT NULL,
    item_id TEXT NOT NULL,
    rollout_ordinal INTEGER NOT NULL,
    created_at_ms INTEGER NOT NULL,
    item_json TEXT NOT NULL, item_type TEXT NOT NULL DEFAULT '', updated_at_ordinal INTEGER NOT NULL DEFAULT 0, started_at_ms INTEGER, completed_at_ms INTEGER,
    PRIMARY KEY (thread_id, turn_id, item_id)
);
CREATE UNIQUE INDEX idx_thread_items_page
    ON thread_items(thread_id, rollout_ordinal);
CREATE INDEX idx_thread_items_by_turn_page
    ON thread_items(thread_id, turn_id, rollout_ordinal);
CREATE TABLE thread_history_projection_state (
    thread_id TEXT PRIMARY KEY,
    next_rollout_byte_offset INTEGER NOT NULL,
    next_rollout_ordinal INTEGER NOT NULL
);
CREATE INDEX idx_thread_items_user_messages
    ON thread_items(thread_id, rollout_ordinal)
    WHERE item_type = 'userMessage';
CREATE INDEX idx_thread_items_updated_page
    ON thread_items(thread_id, updated_at_ordinal);
CREATE INDEX idx_thread_items_by_turn_updated_page
    ON thread_items(thread_id, turn_id, updated_at_ordinal);
CREATE TABLE thread_realtime_items (
    thread_id TEXT NOT NULL,
    item_id TEXT NOT NULL,
    rollout_ordinal INTEGER NOT NULL,
    created_at_ms INTEGER NOT NULL,
    item_type TEXT NOT NULL,
    item_json TEXT NOT NULL,
    PRIMARY KEY (thread_id, item_id)
);
CREATE UNIQUE INDEX idx_thread_realtime_items_page
    ON thread_realtime_items(thread_id, rollout_ordinal);
CREATE INDEX idx_thread_realtime_items_boundary
    ON thread_realtime_items(thread_id, rollout_ordinal)
    WHERE item_type IN ('realtime_session_started', 'realtime_session_closed');
CREATE TRIGGER thread_realtime_items_projection_cleanup
    AFTER DELETE ON thread_history_projection_state
BEGIN
    DELETE FROM thread_realtime_items WHERE thread_id = OLD.thread_id;
END;
CREATE INDEX idx_thread_turns_end_page
    ON thread_turns(thread_id, rollout_end_ordinal, turn_id)
    WHERE rollout_end_ordinal IS NOT NULL;
CREATE INDEX idx_thread_realtime_observed
    ON thread_realtime_items(thread_id, json_extract(item_json, '$.observed_at_ms'), rollout_ordinal, item_id)
    WHERE json_extract(item_json, '$.observed_at_ms') IS NOT NULL;
CREATE INDEX idx_thread_realtime_session_observed
    ON thread_realtime_items(thread_id, json_extract(item_json, '$.realtime_session_id'), json_extract(item_json, '$.observed_at_ms'), rollout_ordinal, item_id)
    WHERE json_extract(item_json, '$.observed_at_ms') IS NOT NULL;
CREATE INDEX idx_thread_realtime_session_position
    ON thread_realtime_items(thread_id, json_extract(item_json, '$.realtime_session_id'), rollout_ordinal, item_id)
    WHERE json_extract(item_json, '$.observed_at_ms') IS NOT NULL;
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(1,'thread history',1,X'3D81349432ECBF6E5255DBE0A075D27811144FD3C32941AC1CBBA640A83E278FA562309FB3B226964EE4251E97B4B513',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(2,'thread items item type',1,X'1461CFFA3015C335F993C4AFEECB729714FC741D663038EBE18288B968AEF006649EB1EF3A0716CE47FE6D08C06045A5',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(3,'turn rollout positions',1,X'CCE3ADB187490E2822A759C2668337CB277656F1FC1A1713542A4F15D23FD5E7E444328A58BE7906067006FAC870A574',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(4,'thread items updated at ordinal',1,X'6A2824BEE2B0670C6BB3BB5AE990F015863C5F6548540834EDDCDE94C470D6AFFA040A6E1E50AB81D75F0A149D19BB77',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(5,'thread realtime items',1,X'BDFAF405F3B733CF7455CA5AA0AFAE13869FD2AD2CF75245E6E268B9B110F331D3D69B01224BFFA66D1107FF938E9D6B',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(6,'thread turn ends',1,X'7AE052FD42A8AB1E7D0FE33127157B9CF2552AB1C8010A3ADECA49B9DD314163DC19663639A4A6BF479B9F25D1A5A16A',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(7,'thread item lifecycle timestamps',1,X'852814C808C7A62178029739CA41C38B9C86F4C366C6C436DFD9E905031F43FFEF927F5C3DCBB7B17F9E5AC04124FC7C',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(8,'thread turn root',1,X'745E4EE42B02C79C4BC742A5405ACBF460FCDAAA44394367CE93D3A3FF29F3876830F1BBEB44BDC87D7AD9AF060A9587',0);
INSERT INTO _sqlx_migrations(version,description,success,checksum,execution_time) VALUES(9,'realtime observation indexes',1,X'53E4D5FBB908630F70CD08854F6F7B6D39B990950F812F5ADFC482E3745786862672FDA502C0462D64BB7C5D1B70DC9D',0);
