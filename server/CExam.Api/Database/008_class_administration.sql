CREATE TABLE IF NOT EXISTS class_administration_lock (
    id TINYINT NOT NULL PRIMARY KEY
);
INSERT IGNORE INTO class_administration_lock(id) VALUES (1);

CREATE TABLE IF NOT EXISTS class_administration_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    operation VARCHAR(16) NOT NULL,
    school_id BIGINT NOT NULL,
    student_id BIGINT NULL,
    source_class_id BIGINT NOT NULL,
    destination_class_id BIGINT NULL,
    operator_name VARCHAR(255) NOT NULL,
    reason VARCHAR(500) NULL,
    created_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
);
