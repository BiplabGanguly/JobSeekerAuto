"""Offline Gemini contract + real local authenticated STARTTLS test. No external HR or model requests."""
import base64
import email
import email.policy
import os
import pathlib
import socketserver
import ssl
import subprocess
import tempfile
import threading

ROOT = pathlib.Path(__file__).resolve().parents[1] / "JobSeekerAutoSource"

def check(test, message):
    assert test, message
    print("PASS:", message, flush=True)

class Fixture(socketserver.StreamRequestHandler):
    """Minimal authenticated STARTTLS receiver, bounded to localhost and synthetic credentials."""
    def reply(self, message):
        self.wfile.write(message.encode() + b"\r\n")
        self.wfile.flush()

    def handle(self):
        self.reply("220 localhost synthetic fixture")
        tls = authenticated = False
        while True:
            raw = self.rfile.readline()
            if not raw:
                break
            command = raw.decode(errors="replace").strip()
            verb = command.split(" ", 1)[0].upper()
            if verb in ("EHLO", "HELO"):
                self.reply("250-localhost\r\n250-AUTH LOGIN\r\n250 SIZE 1000000" if tls else "250-localhost\r\n250 STARTTLS")
            elif verb == "STARTTLS":
                self.reply("220 Ready for TLS")
                self.rfile.close()
                self.wfile.close()
                self.connection = self.server.context.wrap_socket(self.connection, server_side=True)
                self.rfile = self.connection.makefile("rb")
                self.wfile = self.connection.makefile("wb")
                tls = True
            elif verb == "AUTH":
                if not tls or not command.upper().startswith("AUTH LOGIN"):
                    self.reply("535 Unsupported")
                    continue
                parts = command.split()
                if len(parts) > 2:
                    username = base64.b64decode(parts[2]).decode()
                else:
                    self.reply("334 VXNlcm5hbWU6")
                    username = base64.b64decode(self.rfile.readline().strip()).decode()
                self.reply("334 UGFzc3dvcmQ6")
                password = base64.b64decode(self.rfile.readline().strip()).decode()
                authenticated = username == "candidate@example.test" and password == "synthetic-password"
                self.reply("235 Authenticated" if authenticated else "535 Rejected")
            elif verb in ("MAIL", "RCPT"):
                if not (tls and authenticated):
                    self.reply("530 TLS and login required")
                    continue
                if verb == "RCPT":
                    self.server.recipients.append(command)
                self.reply("250 OK")
            elif verb == "DATA":
                if not (tls and authenticated):
                    self.reply("530 TLS and login required")
                    continue
                self.reply("354 End with dot")
                chunks = []
                while True:
                    piece = self.rfile.readline()
                    if piece in (b".\r\n", b".\n", b""):
                        break
                    chunks.append(piece[1:] if piece.startswith(b"..") else piece)
                self.server.messages.append(b"".join(chunks))
                self.reply("250 accepted by local fixture")
            elif verb == "QUIT":
                self.reply("221 bye")
                break
            else:
                self.reply("250 OK")

def main():
    with tempfile.TemporaryDirectory(prefix="email-agent-tls-") as tmp:
        cert, key = pathlib.Path(tmp) / "fixture.pem", pathlib.Path(tmp) / "fixture.key"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1",
                        "-addext", "basicConstraints=critical,CA:TRUE", "-keyout", str(key), "-out", str(cert)], check=True, capture_output=True)
        with socketserver.ThreadingTCPServer(("127.0.0.1", 0), Fixture) as server:
            server.daemon_threads = True
            server.context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            server.context.load_cert_chain(cert, key)
            server.recipients, server.messages = [], []
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            env = {k: v for k, v in os.environ.items() if not k.lower().startswith(("ai__", "mail__", "greenhouse", "emaildelivery__"))}
            env.update({"ASPNETCORE_ENVIRONMENT": "Production", "SSL_CERT_FILE": str(cert)})
            try:
                subprocess.run(["dotnet", "run", "--no-build", "--no-launch-profile", "--", "--verify-email-agent",
                                f"--smtp-fixture-port={server.server_address[1]}"], cwd=ROOT, env=env, check=True)
            finally:
                server.shutdown()
                thread.join()
            recipient = "hr@example.com" if os.environ.get("JOBSEEKER_VERIFY_SQL") else "hr@example.test"
            check(len(server.messages) == 2, "Exactly one HR message and one candidate outcome, both authenticated over STARTTLS")
            check(len(server.recipients) == 2 and recipient in server.recipients[0] and "candidate@example.test" in server.recipients[1], "Correct single HR and candidate recipients")
            application, notification = [email.message_from_bytes(raw, policy=email.policy.default) for raw in server.messages]
            check(application["From"] == "candidate@example.test" and ".NET Developer" in application["Subject"], "Message uses connected sender and personalized subject")
            body = application.get_body(preferencelist=("plain",)).get_content()
            check(all(x in body for x in ["Synthetic Candidate", "C#, SQL", "0000000000", "candidate@example.test", "2 years"]), "Actual SMTP application contains exact candidate-approved facts")
            attachments = list(application.iter_attachments())
            check(len(attachments) == 1 and attachments[0].get_filename() == "resume.pdf" and b"SYNTHETIC RESUME" in attachments[0].get_payload(decode=True), "Actual MIME message contains PDF résumé attachment")
            outcome = notification.get_body(preferencelist=("plain",)).get_content()
            check(recipient in outcome and "Fixture Company" in outcome and "https://example.test/jobs/1" in outcome and "HR receipt not confirmed" in outcome and not list(notification.iter_attachments()), "Candidate notification includes exact recipient, company, link and outcome without another résumé attachment")
            print("All local authenticated SMTP checks passed; no external messages sent.")
if __name__ == "__main__":
    main()
