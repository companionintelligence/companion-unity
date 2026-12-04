"""What the pipeline scripts share: workflow commands, secrets taken out of the environment, and subprocesses."""
import base64
import binascii
import os
import re
import subprocess

# Tool output that can name a certificate's holder; never echoed.
HOLDER_LINE = re.compile(r"CN\s*=|OU\s*=|O\s*=|Owner:|Issuer:|DN:|Distribution:|Developer ID", re.IGNORECASE)
# What mask() was given, so that scrub() hides it too.
MASKED = set()


class Failure(Exception):
    """A step that cannot go on. Its message is the whole story, and names no certificate holder."""


def _escape(value):
    return str(value).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


def mask(value):
    """Asks the runner to hide each line of VALUE in every later log line."""
    for line in str(value or "").splitlines():
        if line.strip():
            MASKED.add(line.strip())
            print("::add-mask::" + _escape(line.strip()), flush=True)


def error(message):
    print("::error::" + _escape(message), flush=True)


def warning(message):
    print("::warning::" + _escape(message), flush=True)


def summary(text):
    """Adds TEXT to the job summary and the log."""
    print(text, flush=True)
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8") as f:
            f.write(text.rstrip("\n") + "\n\n")


def output(name, value):
    path = os.environ.get("GITHUB_OUTPUT")
    if path:
        with open(path, "a", encoding="utf-8") as f:
            f.write("%s=%s\n" % (name, value))


def take(names):
    """The named secrets, removed from this process's environment so that no tool it starts inherits them."""
    return {name: os.environ.pop(name, "") for name in names}


def require(secrets):
    missing = sorted(name for name, value in secrets.items() if not value.strip())
    if missing:
        raise Failure("these secrets are empty: " + ", ".join(missing))


def decode(name, value):
    """The bytes of a base64 secret."""
    try:
        data = base64.b64decode("".join(value.split()), validate=True)
    except (binascii.Error, ValueError):
        raise Failure(name + " is not base64")
    if not data:
        raise Failure(name + " decodes to nothing")
    return data


def write_private(path, data):
    """Writes DATA into a new file that only this user can read."""
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    with os.fdopen(fd, "wb") as f:
        f.write(data)


def scrub(text, lines=15):
    """The last lines of a tool's output, without those that can name a certificate holder, and with masked values
    replaced."""
    kept = [line for line in text.splitlines() if line.strip() and not HOLDER_LINE.search(line)]
    out = "\n".join(kept[-lines:])
    for value in sorted(MASKED, key=len, reverse=True):
        if len(value) >= 4:
            out = out.replace(value, "***")
    return out


def run(args, what, env=None, binary=False, check=True, cwd=None):
    """Runs ARGS and returns what it wrote to stdout (bytes with BINARY). On failure raises Failure naming WHAT,
    after printing the end of the output without certificate holders. Without CHECK returns (code, stdout, stderr)."""
    try:
        result = subprocess.run(args, env=env, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    except OSError as e:
        raise Failure("%s: could not start %s (%s)" % (what, os.path.basename(args[0]), e.strerror))
    out = result.stdout if binary else result.stdout.decode("utf-8", "replace")
    if not check:
        return result.returncode, out, result.stderr.decode("utf-8", "replace")
    if result.returncode != 0:
        said = scrub(result.stderr.decode("utf-8", "replace") or result.stdout.decode("utf-8", "replace"))
        if said:
            print(said, flush=True)
        raise Failure("%s failed (%s exit %d)" % (what, os.path.basename(args[0]), result.returncode))
    return out
