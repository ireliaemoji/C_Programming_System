CREATE TABLE IF NOT EXISTS exam_result_changes (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    exam_id BIGINT NOT NULL,
    attempt_id BIGINT NULL,
    requested_by BIGINT NOT NULL,
    action VARCHAR(20) NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    public_note VARCHAR(500) NULL,
    public_category VARCHAR(40) NULL,
    old_score INT NULL,
    new_score INT NULL,
    old_invalid BOOLEAN NULL,
    new_invalid BOOLEAN NULL,
    status VARCHAR(16) NOT NULL,
    requested_at DATETIME(6) NOT NULL,
    reviewed_at DATETIME(6) NULL,
    reviewed_by BIGINT NULL,
    KEY ix_result_change_exam_status (exam_id,status),
    FOREIGN KEY (exam_id) REFERENCES exams(id),
    FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id),
    FOREIGN KEY (requested_by) REFERENCES app_users(id),
    FOREIGN KEY (reviewed_by) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS school_reviewers (
    school_id BIGINT NOT NULL,
    user_id BIGINT NOT NULL,
    PRIMARY KEY (school_id,user_id),
    FOREIGN KEY (school_id) REFERENCES schools(id),
    FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS account_deletion_requests (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT NOT NULL,
    status VARCHAR(16) NOT NULL DEFAULT 'Pending',
    requested_at DATETIME(6) NOT NULL,
    processed_at DATETIME(6) NULL,
    KEY ix_deletion_account (user_id,id),
    FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS account_status_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    user_id BIGINT NOT NULL,
    action VARCHAR(16) NOT NULL,
    operator_name VARCHAR(128) NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    changed_at DATETIME(6) NOT NULL,
    FOREIGN KEY (user_id) REFERENCES app_users(id)
);

CREATE TABLE IF NOT EXISTS exam_ownership_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    exam_id BIGINT NOT NULL,
    previous_owner BIGINT NOT NULL,
    next_owner BIGINT NOT NULL,
    operator_name VARCHAR(128) NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    changed_at DATETIME(6) NOT NULL,
    FOREIGN KEY (exam_id) REFERENCES exams(id)
);

CREATE TABLE IF NOT EXISTS exam_attendance_history (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    exam_id BIGINT NOT NULL,
    old_assigned INT NOT NULL,
    old_submitted INT NOT NULL,
    new_assigned INT NOT NULL,
    new_submitted INT NOT NULL,
    operator_name VARCHAR(128) NOT NULL,
    reason VARCHAR(1000) NOT NULL,
    changed_at DATETIME(6) NOT NULL,
    FOREIGN KEY (exam_id) REFERENCES exams(id)
);

UPDATE exams e
SET e.attendance_assigned=(SELECT COUNT(*) FROM exam_assignments a WHERE a.exam_id=e.id AND a.access_revoked_at IS NULL),
    e.attendance_submitted=(SELECT COUNT(*) FROM exam_attempts t JOIN exam_assignments a
        ON a.exam_id=t.exam_id AND a.user_id=t.user_id WHERE t.exam_id=e.id
        AND a.access_revoked_at IS NULL AND t.status='Submitted')
WHERE e.grades_published=TRUE AND e.attendance_assigned IS NULL;
