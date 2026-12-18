"""Synthetic browser checks on disposable SQL Server DB and local SMTP, no external email or Gemini key."""
import os, pathlib, re, subprocess, tempfile, time, uuid
from datetime import date, timedelta
import pymssql
import email.message, email.policy, email
import socketserver, ssl, threading
from verify_email_agent import Fixture
from playwright.sync_api import sync_playwright, expect

ROOT = pathlib.Path(__file__).resolve().parents[1] / "JobSeekerAutoSource"
BASE = "http://127.0.0.1:5098"
DB = "JobSeekerBrowser_" + uuid.uuid4().hex[:12]
PDF = b"%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n%%EOF\n"
def check(cond, label):
    assert cond, label
    print("PASS:", label, flush=True)
def eventually(predicate, timeout=45):
    for _ in range(timeout * 4):
        if predicate(): return
        time.sleep(.25)
    raise AssertionError("Timed out")
def register(page, email):
    page.goto(BASE + "/Account/Register")
    page.get_by_label("Email", exact=True).fill(email)
    page.get_by_label("Password", exact=True).fill("DemoOnly!2026")
    page.get_by_label("Confirm password").fill("DemoOnly!2026")
    page.get_by_role("button", name="Create account").click()
    page.wait_for_url("**/profile")
    expect(page.get_by_role("heading", name="Your profile")).to_be_visible(timeout=15000)
    page.wait_for_timeout(700)
def go(page, name):
    page.get_by_role("navigation", name="Main navigation").get_by_role("link", name=name, exact=True).click()
    page.wait_for_timeout(750)
def snap(page, name, out):
    check(page.evaluate("document.documentElement.scrollWidth <= innerWidth + 1"), name + ": no horizontal overflow")
    page.screenshot(path=str(out / (name + ".png")), full_page=True)
def browser_checks(smtp, cert):
    raw = os.environ["JOBSEEKER_VERIFY_SQL"]
    cfg = dict(x.split("=", 1) for x in raw.split(";") if "=" in x)
    source = cfg["Server"].split(",")
    def conn(db=DB):
        return pymssql.connect(server=source[0], port=int(source[1]) if len(source)>1 else 1433, user=cfg["User ID"], password=cfg["Password"], database=db, autocommit=True)
    def query(sql,args=()):
        with conn() as c, c.cursor() as cur:
            cur.execute(sql,args)
            return cur.fetchall() if cur.description else []
    env = {**os.environ, "ASPNETCORE_ENVIRONMENT":"Production", "ConnectionStrings__DefaultConnection":raw.rstrip(";")+";Database="+DB, "Automation__IntervalSeconds":"3", "Mail__Mode":"Preview", "Gemini__ApiKey":"", "SSL_CERT_FILE":str(cert), "EmailDelivery__Profiles__0__Id":"fixture", "EmailDelivery__Profiles__0__Label":"Local SMTP fixture", "EmailDelivery__Profiles__0__Host":"localhost", "EmailDelivery__Profiles__0__Port":str(smtp.server_address[1])}
    with tempfile.TemporaryDirectory() as temp:
        out = pathlib.Path(os.getenv("VERIFY_SCREENSHOTS", temp))
        out.mkdir(exist_ok=True, parents=True)
        published = pathlib.Path(temp)/"published"
        log = pathlib.Path(temp)/"host.log"
        host = None
        try:
            subprocess.run(["dotnet","ef","database","update","--no-build"],cwd=ROOT,env=env,check=True)
            subprocess.run(["dotnet","publish","--no-build","--no-restore","-c","Debug","-o",str(published)],cwd=ROOT,env=env,check=True)
            with log.open("w") as stream:
                host = subprocess.Popen(["dotnet", str(published/"JobSeekerAutoSource.dll"),"--urls",BASE],cwd=published,env=env,stdout=stream,stderr=subprocess.STDOUT)
                eventually(lambda:"Worker completed cycle" in log.read_text())
                with sync_playwright() as p:
                    browser = p.chromium.launch(executable_path=os.getenv("CHROME_PATH"),args=["--no-sandbox"])
                    first = browser.new_context(viewport={"width":1440,"height":900})
                    page = first.new_page()
                    email = "candidate@example.test"
                    register(page,email)
                    owner = query("SELECT Id FROM AspNetUsers WHERE Email=%s",(email,))[0][0]
                    expect(page.get_by_text("Developed and maintained by Biplab")).to_be_visible()
                    check(True,"Footer credits Biplab")
                    for id,val in {"first":"Synthetic","last":"Candidate","email":email,"phone":"0000000000","skills":"C#, SQL","years":"2"}.items():
                        page.locator("#"+id).fill(val)
                    page.locator("#resume").set_input_files({"name":"test.pdf","mimeType":"application/pdf","buffer":PDF})
                    page.get_by_role("button",name="Save profile").click()
                    expect(page.get_by_text("Profile saved.",exact=False)).to_be_visible()
                    check(first.request.get(BASE+"/resume/"+owner).body()==PDF,"Owner downloads uploaded résumé")
                    snap(page,"desktop-profile",out)
                    go(page,"Email settings")
                    expect(page.get_by_role("button", name="Send test email", exact=True)).to_be_disabled()
                    check(True, "Test requires saved sender settings")
                    page.locator("#sender-address").fill(email)
                    page.locator("#sender-password").fill("synthetic-password")
                    page.get_by_role("button",name="Save sending account").click()
                    expect(page.get_by_text("Sending settings saved securely.", exact=False)).to_be_visible()
                    expect(page.get_by_role("button", name="Send test email", exact=True)).to_be_enabled()
                    page.locator("#test-recipient").fill("alternate@example.test")
                    page.get_by_role("button",name="Send test email",exact=True).click()
                    expect(page.get_by_text("Test email accepted by the SMTP server.", exact=False)).to_be_visible(timeout=20000)
                    check(len(smtp.messages)==1 and len(smtp.recipients)==1 and "alternate@example.test" in smtp.recipients[0], "Test sends exactly one real local SMTP message to explicit recipient")
                    import email as email_package
                    received=email_package.message_from_bytes(smtp.messages[0],policy=email_package.policy.default)
                    body=received.get_body(preferencelist=("plain",)).get_content()
                    check(received["From"]=="candidate@example.test" and received["Subject"].startswith("[TEST]"),"Test uses saved authenticated sender and clear test subject")
                    check(all(text in body for text in ["Synthetic Candidate", "candidate@example.test", "0000000000", "C#, SQL", "2 years", "not an actual job application"]), "Test body uses only saved candidate facts and fixed disclaimer")
                    attachments=list(received.iter_attachments())
                    check(len(attachments)==1 and attachments[0].get_filename()=="resume.pdf" and attachments[0].get_payload(decode=True)==PDF,"Test email contains the exact uploaded PDF resume")
                    check(query("SELECT COUNT(*) FROM Applications WHERE UserId=%s",(owner,))[0][0]==0 and query("SELECT COUNT(*) FROM Jobs WHERE OwnerId=%s",(owner,))[0][0]==0, "Test sends without auto-apply or Gemini and creates no job/history rows")
                    page.get_by_role("button",name="Send test email",exact=True).click()
                    expect(page.get_by_text("Please wait at least 30 seconds between tests.",exact=False)).to_be_visible()
                    check(len(smtp.messages)==1, "Repeat test is throttled without a second SMTP message")
                    snap(page,"desktop-email-settings",out)

                    go(page,"Job preferences")
                    page.locator("#titles").fill(".NET Developer")
                    page.locator("#locations").fill("Kolkata")
                    page.locator("#limit").select_option("1")
                    check(page.locator("#limit option").evaluate_all("x => x.map(o=>Number(o.value))")==list(range(1,11)),"Daily limit contains 1–10 only")
                    page.get_by_label("Enable automatic submissions").check()
                    page.get_by_role("button",name="Save preferences").click()
                    expect(page.get_by_text("Preferences saved. Auto-apply is enabled",exact=False)).to_be_visible()
                    snap(page,"desktop-preferences",out)
                    for when in [date.today(),date.today()-timedelta(days=22),date.today()+timedelta(days=2)]:
                        query("INSERT INTO JobsScrapData (posted_date,[text],mail) VALUES (%s,%s,%s)",(str(when), "Example Technology Junior .NET Developer Kolkata on-site full-time requires C# and SQL, minimum 2 years. Email CV.", "hr@example.test"))
                    eventually(lambda:query("SELECT COUNT(*) FROM Applications WHERE UserId=%s",(owner,))[0][0]>=1)
                    check(query("SELECT COUNT(*) FROM Jobs WHERE OwnerId=%s",(owner,))[0][0]==1,"Only current source row imported")
                    go(page,"Tracked jobs")
                    expect(page.get_by_text("Configure your Gemini API key before processing.",exact=False)).to_be_visible()
                    snap(page,"desktop-tracked-jobs",out)
                    go(page,"Application history")
                    expect(page.get_by_text("Configure your Gemini API key before processing.",exact=False)).to_be_visible()
                    snap(page,"desktop-history",out)
                    page.set_viewport_size({"width":390,"height":844})
                    for name in ["Dashboard","Profile","Email settings","Job preferences","Tracked jobs","Application history"]:
                        go(page,name); snap(page,"mobile-"+name.lower().replace(" ","-"),out)
                    second=browser.new_context(viewport={"width":390,"height":844})
                    other=second.new_page()
                    register(other,"other@example.test")
                    check(second.request.get(BASE+"/resume/"+owner).status in [403,404],"Second account cannot download first résumé")
                    go(other,"Application history")
                    check(not other.get_by_text("hr@example.test",exact=False).count(),"Second account cannot see first history")
                    go(other,"Email settings")
                    expect(other.get_by_role("button",name="Send test email",exact=True)).to_be_disabled()
                    check(True,"Second account has no access to first sender credentials")
                    browser.close()
        finally:
            if host is not None:
                host.terminate()
                host.wait(timeout=10)
            if log.exists(): print(log.read_text()[-2400:],flush=True)
            with conn("master") as c, c.cursor() as cur:
                cur.execute("IF DB_ID(%s) IS NOT NULL BEGIN ALTER DATABASE ["+DB+"] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ["+DB+"]; END",(DB,))
def main():
    with tempfile.TemporaryDirectory(prefix="verify-smtp-test-") as tmp:
        cert, key = pathlib.Path(tmp)/"fixture.pem", pathlib.Path(tmp)/"fixture.key"
        subprocess.run(["openssl","req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=localhost","-addext","subjectAltName=DNS:localhost,IP:127.0.0.1","-addext","basicConstraints=critical,CA:TRUE","-keyout",str(key),"-out",str(cert)],check=True,capture_output=True)
        with socketserver.ThreadingTCPServer(("127.0.0.1",0),Fixture) as smtp:
            smtp.daemon_threads=True
            smtp.context=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            smtp.context.load_cert_chain(cert,key)
            smtp.recipients,smtp.messages=[],[]
            thread=threading.Thread(target=smtp.serve_forever,daemon=True)
            thread.start()
            try: browser_checks(smtp,cert)
            finally:
                smtp.shutdown()
                thread.join()
if __name__ == "__main__": main()
