CREATE TABLE IF NOT EXISTS exam_templates (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    teacher_id BIGINT NOT NULL,
    name VARCHAR(200) NOT NULL,
    instructions TEXT NOT NULL,
    items JSON NOT NULL,
    version INT NOT NULL DEFAULT 1,
    INDEX ix_exam_template_teacher (teacher_id,id),
    FOREIGN KEY (teacher_id) REFERENCES app_users(id)
) CHARACTER SET utf8mb4;
