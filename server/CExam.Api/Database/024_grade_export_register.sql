CREATE TABLE IF NOT EXISTS grade_exports (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    exam_id BIGINT NOT NULL,
    file_name VARCHAR(120) NOT NULL,
    created_at DATETIME(6) NOT NULL,
    UNIQUE KEY uq_grade_export_file_name(file_name),
    KEY ix_grade_exports_exam(exam_id,id),
    FOREIGN KEY (exam_id) REFERENCES exams(id)
);

CREATE TABLE IF NOT EXISTS grade_export_recipients (
    export_id BIGINT NOT NULL,
    user_id BIGINT NOT NULL,
    PRIMARY KEY (export_id,user_id),
    FOREIGN KEY (export_id) REFERENCES grade_exports(id) ON DELETE CASCADE,
    FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS grade_export_students (
    export_id BIGINT NOT NULL,
    user_id BIGINT NOT NULL,
    PRIMARY KEY (export_id,user_id),
    KEY ix_grade_export_students_user(user_id,export_id),
    FOREIGN KEY (export_id) REFERENCES grade_exports(id) ON DELETE CASCADE,
    FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS grade_export_notices (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    export_id BIGINT NOT NULL,
    user_id BIGINT NOT NULL,
    action VARCHAR(16) NOT NULL,
    event_id BIGINT NOT NULL,
    created_at DATETIME(6) NOT NULL,
    read_at DATETIME(6) NULL,
    UNIQUE KEY uq_grade_export_notice(export_id,user_id,action,event_id),
    KEY ix_grade_export_notices_user(user_id,read_at,id),
    FOREIGN KEY (export_id,user_id) REFERENCES grade_export_recipients(export_id,user_id) ON DELETE CASCADE
);
