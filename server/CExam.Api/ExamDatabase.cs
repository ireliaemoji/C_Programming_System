using Microsoft.AspNetCore.Identity;
using MySqlConnector;

public sealed class ExamDatabase
{
    private const string SchemaLockName = "CONCAT('cexam:accounts:', LEFT(SHA2(DATABASE(),256), 40))";
    private readonly string connectionString;
    private readonly SemaphoreSlim schemaLock = new(1, 1);
    private volatile bool schemaReady;

    private readonly IPasswordHasher<UserRecord> passwords;
    private readonly bool seedDemoAccounts;

    public ExamDatabase(string connectionString, IPasswordHasher<UserRecord> passwords, bool seedDemoAccounts)
    {
        this.connectionString = connectionString;
        this.passwords = passwords;
        this.seedDemoAccounts = seedDemoAccounts;
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (schemaReady) return;
        await schemaLock.WaitAsync(cancellationToken);
        try
        {
            if (schemaReady) return;
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            using var acquire = new MySqlCommand($"SELECT GET_LOCK({SchemaLockName}, 15)", connection);
            if (Convert.ToInt32(await acquire.ExecuteScalarAsync(cancellationToken)) != 1)
                throw new InvalidOperationException("Could not acquire the database migration lock.");

            try { await InitializeAsync(connection, cancellationToken); }
            finally { await ExecuteAsync(connection, $"DO RELEASE_LOCK({SchemaLockName})", CancellationToken.None); }
            schemaReady = true;
        }
        finally { schemaLock.Release(); }
    }

    private async Task InitializeAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS app_users (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                username VARCHAR(64) NOT NULL UNIQUE,
                password_hash VARCHAR(256) NOT NULL,
                role VARCHAR(32) NOT NULL,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS questions (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                owner_id BIGINT NULL,
                stem TEXT NOT NULL,
                option_a VARCHAR(500) NOT NULL,
                option_b VARCHAR(500) NOT NULL,
                option_c VARCHAR(500) NOT NULL,
                option_d VARCHAR(500) NOT NULL,
                correct_option TINYINT NOT NULL,
                is_published BOOLEAN NOT NULL DEFAULT TRUE,
                visibility VARCHAR(32) NOT NULL DEFAULT 'PublicPractice'
            )
            """, cancellationToken);
        await EnsureColumnAsync(connection, "questions", "points", "INT NOT NULL DEFAULT 1", cancellationToken);
        await EnsureColumnAsync(connection, "questions", "owner_id", "BIGINT NULL", cancellationToken);
        await EnsureColumnAsync(connection, "questions", "visibility", "VARCHAR(32) NOT NULL DEFAULT 'PublicPractice'", cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS question_answers (
                user_id BIGINT NOT NULL,
                question_id BIGINT NOT NULL,
                selected_option TINYINT NOT NULL,
                is_correct BOOLEAN NOT NULL,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (user_id, question_id),
                CONSTRAINT fk_answer_user FOREIGN KEY (user_id) REFERENCES app_users(id),
                CONSTRAINT fk_answer_question FOREIGN KEY (question_id) REFERENCES questions(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exams (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                title VARCHAR(200) NOT NULL,
                created_by BIGINT NOT NULL,
                is_published BOOLEAN NOT NULL DEFAULT TRUE,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                CONSTRAINT fk_exam_creator FOREIGN KEY (created_by) REFERENCES app_users(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exam_questions (
                exam_id BIGINT NOT NULL,
                question_id BIGINT NOT NULL,
                sort_order INT NOT NULL,
                points INT NOT NULL DEFAULT 1,
                stem TEXT NULL,
                option_a VARCHAR(500) NULL,
                option_b VARCHAR(500) NULL,
                option_c VARCHAR(500) NULL,
                option_d VARCHAR(500) NULL,
                correct_option TINYINT NULL,
                PRIMARY KEY (exam_id, question_id),
                CONSTRAINT fk_exam_question_exam FOREIGN KEY (exam_id) REFERENCES exams(id),
                CONSTRAINT fk_exam_question_question FOREIGN KEY (question_id) REFERENCES questions(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exam_attempts (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                exam_id BIGINT NOT NULL,
                user_id BIGINT NOT NULL,
                status VARCHAR(32) NOT NULL DEFAULT 'InProgress',
                started_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                submitted_at TIMESTAMP NULL,
                total_score INT NULL,
                UNIQUE KEY uq_exam_attempt_user (exam_id, user_id),
                CONSTRAINT fk_attempt_exam FOREIGN KEY (exam_id) REFERENCES exams(id),
                CONSTRAINT fk_attempt_user FOREIGN KEY (user_id) REFERENCES app_users(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exam_answers (
                attempt_id BIGINT NOT NULL,
                question_id BIGINT NOT NULL,
                selected_option TINYINT NOT NULL,
                is_correct BOOLEAN NOT NULL,
                points INT NOT NULL DEFAULT 0,
                PRIMARY KEY (attempt_id, question_id),
                CONSTRAINT fk_exam_answer_attempt FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id),
                CONSTRAINT fk_exam_answer_question FOREIGN KEY (question_id) REFERENCES questions(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exam_assignments (
                exam_id BIGINT NOT NULL,
                user_id BIGINT NOT NULL,
                PRIMARY KEY (exam_id, user_id),
                CONSTRAINT fk_exam_assignment_exam FOREIGN KEY (exam_id) REFERENCES exams(id),
                CONSTRAINT fk_exam_assignment_user FOREIGN KEY (user_id) REFERENCES app_users(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS classes (
                id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,
                name VARCHAR(120) NOT NULL,
                join_code VARCHAR(32) NOT NULL UNIQUE,
                teacher_id BIGINT NOT NULL,
                is_open BOOLEAN NOT NULL DEFAULT TRUE,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                CONSTRAINT fk_class_teacher FOREIGN KEY (teacher_id) REFERENCES app_users(id)
            )
            """, cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS class_members (
                class_id BIGINT NOT NULL,
                user_id BIGINT NOT NULL,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                PRIMARY KEY (class_id, user_id),
                CONSTRAINT fk_class_member_class FOREIGN KEY (class_id) REFERENCES classes(id),
                CONSTRAINT fk_class_member_user FOREIGN KEY (user_id) REFERENCES app_users(id)
            )
            """, cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "stem", "TEXT NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "option_a", "VARCHAR(500) NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "option_b", "VARCHAR(500) NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "option_c", "VARCHAR(500) NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "option_d", "VARCHAR(500) NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exam_questions", "correct_option", "TINYINT NULL", cancellationToken);
        // Legacy exams can only freeze the question content available at upgrade.
        await ExecuteAsync(connection, """
            UPDATE exam_questions eq JOIN questions q ON q.id=eq.question_id
            SET eq.stem=q.stem, eq.option_a=q.option_a, eq.option_b=q.option_b,
                eq.option_c=q.option_c, eq.option_d=q.option_d, eq.correct_option=q.correct_option
            WHERE eq.correct_option IS NULL
            """, cancellationToken);
        await EnsureColumnAsync(connection, "exam_answers", "revision", "BIGINT NOT NULL DEFAULT 0", cancellationToken);
        await EnsureColumnAsync(connection, "exams", "start_at", "DATETIME NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exams", "end_at", "DATETIME NULL", cancellationToken);
        await EnsureColumnAsync(connection, "exams", "grades_published", "BOOLEAN NOT NULL DEFAULT FALSE", cancellationToken);
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS exam_grade_overrides (
                attempt_id BIGINT NOT NULL,
                question_id BIGINT NOT NULL,
                points INT NOT NULL,
                PRIMARY KEY (attempt_id, question_id),
                CONSTRAINT fk_grade_override_attempt FOREIGN KEY (attempt_id) REFERENCES exam_attempts(id),
                CONSTRAINT fk_grade_override_question FOREIGN KEY (question_id) REFERENCES questions(id)
            )
            """, cancellationToken);
        await ApplyVersionedMigrationsAsync(connection, cancellationToken);
        if (seedDemoAccounts)
        {
            await SeedAccountAsync(connection, "student", "student123", "Student", cancellationToken);
            await SeedAccountAsync(connection, "teacher", "teacher123", "Teacher", cancellationToken);
        }
        await ExecuteAsync(connection, """
            INSERT IGNORE INTO questions(id, owner_id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, practice_explanation) VALUES
            (1, NULL, '下列哪个是合法的 C 语言 main 函数声明？', 'void main()', 'int main(void)', 'main()', 'function main()', 2, TRUE, 'PublicPractice', 'int main(void) 表示函数不接收参数，返回 int 类型的程序退出状态。'),
            (2, NULL, 'C 语言中用于输出格式化文本的函数是？', 'scanf', 'printf', 'malloc', 'strlen', 2, TRUE, 'PublicPractice', 'printf 按格式字符串输出文本。scanf 读取输入，malloc 分配内存，strlen 计算字符串长度。'),
            (3, NULL, '表达式 2 + 3 * 4 的结果是？', '20', '14', '24', '9', 2, TRUE, 'PublicPractice', '乘法的优先级高于加法，先算 3 × 4，再加 2，结果是 14。')
            """, cancellationToken);
    }

    private async Task SeedAccountAsync(MySqlConnection connection, string name, string password, string role, CancellationToken ct)
    {
        using var command = new MySqlCommand("""
            INSERT IGNORE INTO app_users(username, password_hash, role) VALUES (@name, @hash, @role)
            """, connection);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@hash", passwords.HashPassword(new UserRecord(0, name, "", role), password));
        command.Parameters.AddWithValue("@role", role);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ApplyVersionedMigrationsAsync(MySqlConnection connection, CancellationToken ct)
    {
        await ExecuteAsync(connection, """
            CREATE TABLE IF NOT EXISTS schema_migrations (version INT NOT NULL PRIMARY KEY)
            """, ct);
        await ApplyMigrationAsync(connection, 2, "002_accounts.sql", ct);
        await ApplyMigrationAsync(connection, 3, "003_exam_question_types.sql", ct);
        using var check = new MySqlCommand("SELECT version FROM schema_migrations WHERE version=4", connection);
        if (await check.ExecuteScalarAsync(ct) is null)
        {
            await EnsureColumnAsync(connection, "exam_attempts", "write_session_hash", "CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL", ct);
            await ExecuteAsync(connection, "INSERT INTO schema_migrations(version) VALUES (4)", ct);
        }
        await ApplyMigrationAsync(connection, 5, "005_practice_review.sql", ct);
        await ApplyMigrationAsync(connection, 6, "006_school_identity.sql", ct);
        await ApplyMigrationAsync(connection, 7, "007_teacher_school.sql", ct);
        await ApplyMigrationAsync(connection, 8, "008_class_administration.sql", ct);
        await ApplyMigrationAsync(connection, 9, "009_school_roster.sql", ct);
        await ApplyMigrationAsync(connection, 10, "010_school_identity_revocation.sql", ct);
        await ApplyMigrationAsync(connection, 11, "011_exam_templates.sql", ct);
        await ApplyMigrationAsync(connection, 12, "012_exam_events.sql", ct);
        await ApplyMigrationAsync(connection, 13, "013_invalid_attempts.sql", ct);
        await ApplyMigrationAsync(connection, 14, "014_practice_history.sql", ct);
        await ApplyMigrationAsync(connection, 15, "015_exam_governance.sql", ct);
        await ApplyMigrationAsync(connection, 16, "016_account_recovery.sql", ct);
        await ApplyMigrationAsync(connection, 17, "017_class_ownership.sql", ct);
        await ApplyMigrationAsync(connection, 18, "018_account_deletion.sql", ct);
        await ApplyMigrationAsync(connection, 19, "019_exam_class_statistics.sql", ct);
        await ApplyMigrationAsync(connection, 20, "020_program_rejudge.sql", ct);
        await ApplyMigrationAsync(connection, 21, "021_practice_catalog.sql", ct);
        await ApplyMigrationAsync(connection, 22, "022_question_sharing.sql", ct);
        await ApplyMigrationAsync(connection, 23, "023_school_exam_retention.sql", ct);
        await ApplyMigrationAsync(connection, 24, "024_grade_export_register.sql", ct);
    }

    private static async Task ApplyMigrationAsync(MySqlConnection connection, int version, string resource, CancellationToken ct)
    {
        using var check = new MySqlCommand("SELECT version FROM schema_migrations WHERE version=@version", connection);
        check.Parameters.AddWithValue("@version", version);
        if (await check.ExecuteScalarAsync(ct) is not null) return;

        if (version == 3) await AddTypedQuestionColumnsAsync(connection, ct);
        if (version == 5) await EnsureColumnAsync(connection, "questions", "practice_explanation", "VARCHAR(500) NULL", ct);
        if (version == 7) await EnsureColumnAsync(connection, "classes", "school_id", "BIGINT NULL", ct);
        if (version == 9) await EnsureColumnAsync(connection, "teacher_school_grants", "can_manage_roster", "BOOLEAN NOT NULL DEFAULT FALSE", ct);
        if (version == 10)
        {
            await EnsureColumnAsync(connection, "exams", "school_id", "BIGINT NULL", ct);
            await EnsureColumnAsync(connection, "exam_assignments", "access_revoked_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "school_roster_history", "former_user_id", "BIGINT NULL", ct);
        }
        if (version == 11) await EnsureColumnAsync(connection, "exams", "instructions", "TEXT NULL", ct);
        if (version == 13) await EnsureColumnAsync(connection, "exam_attempts", "invalid_reason", "VARCHAR(1000) NULL", ct);
        if (version == 23)
        {
            await EnsureColumnAsync(connection, "exams", "grades_published_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "exams", "answers_expired_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "exams", "results_expired_at", "DATETIME(6) NULL", ct);
        }
        if (version == 22)
        {
            await EnsureColumnAsync(connection, "questions", "question_source", "VARCHAR(200) NULL", ct);
            await EnsureColumnAsync(connection, "questions", "question_template", "TEXT NULL", ct);
            await EnsureColumnAsync(connection, "practice_history", "text_answer_hash", "CHAR(64) CHARACTER SET ascii NULL", ct);
            await EnsureColumnAsync(connection, "practice_history", "text_result", "JSON NULL", ct);
        }
        if (version == 21)
        {
            await EnsureColumnAsync(connection, "questions", "practice_topic", "VARCHAR(64) NULL", ct);
            await EnsureColumnAsync(connection, "questions", "practice_difficulty", "TINYINT NULL", ct);
        }
        if (version == 15)
        {
            await EnsureColumnAsync(connection, "exams", "voided_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "exams", "void_public_note", "VARCHAR(500) NULL", ct);
            await EnsureColumnAsync(connection, "exams", "event_retention_hold", "BOOLEAN NOT NULL DEFAULT FALSE", ct);
            await EnsureColumnAsync(connection, "exams", "attendance_assigned", "INT NULL", ct);
            await EnsureColumnAsync(connection, "exams", "attendance_submitted", "INT NULL", ct);
            await EnsureColumnAsync(connection, "exam_attempts", "invalid_category", "VARCHAR(40) NULL", ct);
            await EnsureColumnAsync(connection, "exam_attempts", "invalid_public_note", "VARCHAR(500) NULL", ct);
            await EnsureColumnAsync(connection, "exam_attempts", "published_score_override", "INT NULL", ct);
            await EnsureColumnAsync(connection, "exam_attempts", "corrected_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "app_users", "disabled_at", "DATETIME(6) NULL", ct);
        }
        if (version == 17)
        {
            await EnsureColumnAsync(connection, "exams", "responsible_teacher_id", "BIGINT NULL", ct);
            await EnsureColumnAsync(connection, "exams", "has_direct_assignments", "BOOLEAN NOT NULL DEFAULT FALSE", ct);
        }
        if (version == 18)
        {
            await EnsureColumnAsync(connection, "account_deletion_requests", "approved_at", "DATETIME(6) NULL", ct);
            await EnsureColumnAsync(connection, "account_deletion_requests", "approved_by", "VARCHAR(128) NULL", ct);
        }
        using var stream = typeof(ExamDatabase).Assembly.GetManifestResourceStream("CExam.Api.Database." + resource)
            ?? throw new InvalidOperationException($"Database migration {version} is missing.");
        using var reader = new StreamReader(stream);
        var migration = await reader.ReadToEndAsync(ct);
        if (version == 23)
        {
            // MySQL commits index creation before recording the migration. Resume after an interrupted startup.
            using var index = new MySqlCommand("""
                SELECT 1 FROM information_schema.statistics
                WHERE table_schema=DATABASE() AND table_name='exams' AND index_name='ix_school_exam_retention'
                LIMIT 1
                """, connection);
            if (await index.ExecuteScalarAsync(ct) is null)
                await ExecuteAsync(connection, migration, ct);
        }
        else await ExecuteAsync(connection, migration, ct);
        using var mark = new MySqlCommand("INSERT INTO schema_migrations(version) VALUES (@version)", connection);
        mark.Parameters.AddWithValue("@version", version);
        await mark.ExecuteNonQueryAsync(ct);
    }

    private static async Task AddTypedQuestionColumnsAsync(MySqlConnection connection, CancellationToken ct)
    {
        foreach (var table in new[] { "questions", "exam_questions" })
        {
            await EnsureColumnAsync(connection, table, "question_type", "VARCHAR(16) NOT NULL DEFAULT 'SingleChoice'", ct);
            await EnsureColumnAsync(connection, table, "definition", "JSON NULL", ct);
        }
        await EnsureColumnAsync(connection, "exam_answers", "answer_text", "MEDIUMTEXT NULL", ct);
        await EnsureColumnAsync(connection, "exam_answers", "judge_status", "VARCHAR(24) NULL", ct);
        await EnsureColumnAsync(connection, "exam_answers", "judge_results", "JSON NULL", ct);
        await EnsureColumnAsync(connection, "exam_answers", "judge_lease", "CHAR(32) NULL", ct);
        await EnsureColumnAsync(connection, "exam_answers", "judge_lease_until", "DATETIME(6) NULL", ct);
        await EnsureColumnAsync(connection, "exam_grade_overrides", "feedback", "VARCHAR(1000) NULL", ct);
    }

    private static async Task EnsureColumnAsync(MySqlConnection connection, string table, string column, string definition, CancellationToken cancellationToken)
    {
        await using var check = new MySqlCommand("SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME=@column", connection);
        check.Parameters.AddWithValue("@table", table); check.Parameters.AddWithValue("@column", column);
        if (Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) == 0)
            await ExecuteAsync(connection, $"ALTER TABLE `{table}` ADD COLUMN `{column}` {definition}", cancellationToken);
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
