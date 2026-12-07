-- SQL: WordPress-like query
SELECT p.ID, p.post_title, COUNT(c.comment_ID) AS comments
FROM wp_posts AS p
LEFT JOIN wp_comments AS c ON c.comment_post_ID = p.ID
WHERE p.post_status = 'publish'
  AND p.post_date >= '2026-01-01'
GROUP BY p.ID
HAVING COUNT(c.comment_ID) > 5
ORDER BY comments DESC
LIMIT 10;
