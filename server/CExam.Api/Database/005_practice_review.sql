CREATE TABLE IF NOT EXISTS practice_review (
    user_id BIGINT NOT NULL,
    question_id BIGINT NOT NULL,
    corrected_at DATETIME(6) NULL,
    updated_at DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
    PRIMARY KEY (user_id, question_id),
    FOREIGN KEY (user_id) REFERENCES app_users(id) ON DELETE CASCADE,
    FOREIGN KEY (question_id) REFERENCES questions(id) ON DELETE CASCADE
);

INSERT IGNORE INTO practice_review(user_id, question_id, updated_at)
SELECT a.user_id, a.question_id, a.created_at
FROM question_answers a JOIN questions q ON q.id=a.question_id
WHERE a.is_correct=FALSE AND q.is_published=TRUE AND q.visibility='PublicPractice' AND q.question_type='SingleChoice';

UPDATE questions
SET practice_explanation = CASE id
    WHEN 1 THEN 'int main(void) 表示函数不接收参数，返回 int 类型的程序退出状态。'
    WHEN 2 THEN 'printf 按格式字符串输出文本。scanf 读取输入，malloc 分配内存，strlen 计算字符串长度。'
    WHEN 3 THEN '乘法的优先级高于加法，先算 3 × 4，再加 2，结果是 14。'
END
WHERE owner_id IS NULL AND practice_explanation IS NULL AND (
    (id=1 AND stem='下列哪个是合法的 C 语言 main 函数声明？' AND option_b='int main(void)') OR
    (id=2 AND stem='C 语言中用于输出格式化文本的函数是？' AND option_b='printf') OR
    (id=3 AND stem='表达式 2 + 3 * 4 的结果是？' AND option_b='14')
) AND correct_option=2;
