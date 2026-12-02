UPDATE exams e
JOIN teacher_school_grants g ON g.user_id=e.created_by
    AND g.redeemed_at < TIMESTAMPADD(SECOND,UNIX_TIMESTAMP(e.created_at),'1970-01-01 00:00:00') + INTERVAL 1 SECOND
SET e.school_id=g.school_id
WHERE e.school_id IS NULL;
