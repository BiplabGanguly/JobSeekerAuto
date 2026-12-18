# JobSeeker Auto V7 — verified results

- Restore and build succeeded: .NET 10, zero warnings and zero errors.
- SQL Server migration applied successfully to a disposable SQL Server 2022 Developer database. EF reported no pending model changes, so existing V6 installations need no new migration.
- New Send test email UI tested at 1440px desktop and 390px mobile against a local authenticated STARTTLS server. The test actually sent one MIME email with the exact uploaded PDF. The original automated application and outcome notification flow was also re-tested successfully.
- Browser test used only synthetic profile, email addresses and credentials; no external mail or live Gemini API calls. SQL Server authentication on the user's own localhost and actual Gmail delivery were not tested.

## Browser and manual SMTP test
- PASS: Footer credits Biplab
- PASS: Owner downloads uploaded résumé
- PASS: desktop-profile: no horizontal overflow
- PASS: Test requires saved sender settings
- PASS: Test sends exactly one real local SMTP message to explicit recipient
- PASS: Test uses saved authenticated sender and clear test subject
- PASS: Test body uses only saved candidate facts and fixed disclaimer
- PASS: Test email contains the exact uploaded PDF resume
- PASS: Test sends without auto-apply or Gemini and creates no job/history rows
- PASS: Repeat test is throttled without a second SMTP message
- PASS: desktop-email-settings: no horizontal overflow
- PASS: Daily limit contains 1–30 only
- PASS: desktop-preferences: no horizontal overflow
- PASS: Only current source row imported
- PASS: desktop-tracked-jobs: no horizontal overflow
- PASS: desktop-history: no horizontal overflow
- PASS: mobile-dashboard: no horizontal overflow
- PASS: mobile-profile: no horizontal overflow
- PASS: mobile-email-settings: no horizontal overflow
- PASS: mobile-job-preferences: no horizontal overflow
- PASS: mobile-tracked-jobs: no horizontal overflow
- PASS: mobile-application-history: no horizontal overflow
- PASS: Second account cannot download first résumé
- PASS: Second account cannot see first history
- PASS: Second account has no access to first sender credentials

## Existing Gemini, SQL Server and SMTP regression checks
- PASS: Inclusive 21-day window excludes stale and future posts
- PASS: Live source date and content rechecked
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Gemini extracts exact source metadata and matching evidence
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Gemini-generated wording renders exact profile details locally
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Mismatched job never generates another draft
- PASS: Invalid generated header is rejected
- PASS: Malformed multiple recipients rejected
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: SQL Server worker imports recent valid posts, deduplicates, submits one preview and enforces daily cap
- PASS: Company and recipient tracked in SQL Server
- PASS: Other owner cannot view application history
- PASS: Pause preserves preview history and no actual sends
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Official Gemini request shape and key header
- PASS: Gemini request omits candidate contact, recruiter mailbox and sender secret
- PASS: Real local SMTP acceptance counted once
- PASS: Independent confirmation sent to owner
- All available Gemini and email checks passed; no live API or external mail used.
- PASS: Exactly one HR message and one candidate outcome, both authenticated over STARTTLS
- PASS: Correct single HR and candidate recipients
- PASS: Message uses connected sender and personalized subject
- PASS: Actual SMTP application contains exact candidate-approved facts
- PASS: Actual MIME message contains PDF résumé attachment
- PASS: Candidate notification includes exact recipient, company, link and outcome without another résumé attachment
- All local authenticated SMTP checks passed; no external messages sent.

Both test processes exited successfully. Desktop and mobile Email settings screenshots were inspected. A production deployment should protect persistent Data Protection keys at rest; the temporary Linux host emitted the standard warning for unencrypted key storage.
