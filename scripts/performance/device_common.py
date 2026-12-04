"""ADB helpers for development acceptance; never reads real photo folders."""
import io
import pathlib
import shutil
import subprocess
import tarfile


class Device:
    def __init__(self, serial=None, adb=None):
        default = pathlib.Path(r"D:\Android\android-sdk\platform-tools\adb.exe")
        self.adb = adb or (str(default) if default.exists() else shutil.which("adb"))
        if not self.adb:
            raise SystemExit("ADB not found; provide --adb.")
        if not serial:
            rows = subprocess.check_output([self.adb, "devices"]).decode().splitlines()[1:]
            devices = [r.split()[0] for r in rows if len(r.split()) >= 2
                       and r.split()[1] == "device" and not r.startswith("emulator-")]
            if len(devices) != 1:
                raise SystemExit("Connect one authorized physical device or provide --serial.")
            serial = devices[0]
        self.serial = serial

    def run(self, *args, check=True, input=None):
        return subprocess.run([self.adb, "-s", self.serial, *args], input=input,
                              capture_output=True, check=check)

    def text(self, *args):
        return self.run(*args).stdout.decode("utf-8", "replace").strip()

    def private(self, path):
        return self.run("exec-out", "run-as", "com.phototime.app", "cat", path, check=False)

    def receive_reports(self, output):
        output = pathlib.Path(output).resolve()
        output.mkdir(parents=True, exist_ok=True)
        data = self.run("exec-out", "run-as", "com.phototime.app", "tar", "-cf", "-",
                        "-C", "files/performance-validation/exports", ".").stdout
        with tarfile.open(fileobj=io.BytesIO(data)) as archive:
            for member in archive.getmembers():
                if not member.isfile():
                    continue
                target = (output / member.name).resolve()
                if not target.is_relative_to(output):
                    raise ValueError("Unsafe archive entry")
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(archive.extractfile(member).read())
