CREATE TABLE IF NOT EXISTS schools (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    name VARCHAR(120) COLLATE utf8mb4_0900_as_cs NOT NULL UNIQUE
) CHARACTER SET utf8mb4;

CREATE TABLE IF NOT EXISTS school_students (
    id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    school_id BIGINT NOT NULL,
    student_number VARCHAR(64) COLLATE utf8mb4_0900_bin NOT NULL,
    student_name VARCHAR(120) NOT NULL,
    administrative_class VARCHAR(120) NOT NULL,
    activation_hash BINARY(32) NOT NULL UNIQUE,
    activation_expires_at DATETIME(6) NULL,
    user_id BIGINT NULL UNIQUE,
    bound_at DATETIME(6) NULL,
    UNIQUE KEY uq_school_student (school_id, student_number),
    FOREIGN KEY (school_id) REFERENCES schools(id),
    FOREIGN KEY (user_id) REFERENCES app_users(id) ON DELETE SET NULL
) CHARACTER SET utf8mb4;
