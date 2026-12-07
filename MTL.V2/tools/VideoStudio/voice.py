import json
from pathlib import Path
from vieneu import Vieneu

if __name__ == "__main__":
    lines = json.loads(Path('speech.json').read_text('utf-8'))
    model = Vieneu(mode="v3turbo", device="cuda", backend="torch")
    for i, text in enumerate(lines):
        if Path(f'part{i}.wav').exists():
            continue
        audio = model.infer(text,voice="Hải Đăng",temperature=0.72,top_k=25,top_p=0.95,apply_watermark=False)
        model.save(audio, Path.cwd()/f'part{i}.wav')
