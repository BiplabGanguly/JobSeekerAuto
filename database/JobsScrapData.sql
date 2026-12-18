-- EF migrations create the table; this file is an operator reference.
-- Run these statements in the JobSeekerAuto database.
-- Use only genuine recruitment posts explicitly inviting email applications.
SELECT id, posted_date, [text], mail
FROM dbo.JobsScrapData
ORDER BY posted_date DESC, id DESC;

-- Synthetic example; .test is not a real mailbox. Leave Allow real HR emails unchecked.
-- Replace this example with a verified vacancy and its actual advertised address.
INSERT INTO dbo.JobsScrapData (posted_date, [text], mail)
VALUES (CONVERT(date, SYSDATETIMEOFFSET() AT TIME ZONE 'India Standard Time'),
        N'Example Technology: Junior .NET Developer, Kolkata, on-site, full-time. Requires C# and SQL, minimum 2 years of experience. Email applications with résumé to hr@example.test.',
        N'hr@example.test');

-- Today through 21 days ago (inclusive), in the configured catalog time zone.
DECLARE @Today date = CONVERT(date, SYSDATETIMEOFFSET() AT TIME ZONE 'India Standard Time');
SELECT id, posted_date, [text], mail
FROM dbo.JobsScrapData
WHERE posted_date BETWEEN DATEADD(day, -21, @Today) AND @Today
ORDER BY posted_date DESC;
