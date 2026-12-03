import subprocess,json,pathlib,hashlib
from PIL import Image
root=pathlib.Path(__file__).resolve().parent.parent
out=root/'artifacts/native-android-check'
out.mkdir(exist_ok=True)
import sys
adb=sys.argv[1] if len(sys.argv)>1 else 'adb'
def read(p):
    return subprocess.check_output([adb,'-s','emulator-5554','exec-out','run-as','com.phototime.app','cat','files/sample-validation/'+p])
report=json.loads(read('result.json'))
(out/'result.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
checks=[]
for item in report['Results']:
    name=item['File']
    assert pathlib.Path(name).name==name and name.endswith('.jpg')
    modified=out/name
    modified.write_bytes(read(name))
    reference=pathlib.Path(sys.argv[2]) if len(sys.argv)>2 else root/'artifacts/sample-check-04'
    exact_match=modified.read_bytes()==(reference/name).read_bytes()
    assert exact_match, 'Android output differs from independently checked desktop patch'
    original=root/'images'/name
    restored=read(name.replace('.jpg','.input.jpg.restored'))
    assert hashlib.sha256(restored).hexdigest().upper()==item['OriginalSha256']
    a=Image.open(original); b=Image.open(modified)
    same=hashlib.sha256(a.tobytes()).digest()==hashlib.sha256(b.tobytes()).digest()
    ea=a.getexif().get_ifd(34665); eb=b.getexif().get_ifd(34665)
    changed=[k for k in set(ea)|set(eb) if ea.get(k)!=eb.get(k)]
    gpssame=a.getexif().get_ifd(34853)==b.getexif().get_ifd(34853)
    checks.append(dict(file=name,pixels_identical=same,gps_identical=gpssame,exif_original=eb.get(36867),changed_exif_tags=changed,restored_exactly=True,desktop_patch_identical=exact_match))
    assert same
text=json.dumps(checks,ensure_ascii=False,indent=2)
print(text)
(out/'independent-check.json').write_text(text,encoding='utf-8')
