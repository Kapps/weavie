import concurrent.futures, os, sys, tempfile, subprocess, threading
from pathlib import Path
exe=Path('.e2e-bundle/fake-claude/Weavie.FakeClaude.exe').resolve()
os.environ['WEAVIE_FAKE_CLAUDE_INFERENCE']='workflow'
q='Input JSON:\n{"choices":[{"label":"alpha"},{"label":"beta"}]}\n\nRespond with exactly'
with tempfile.TemporaryDirectory() as cwd:
    Path(cwd,'inference-answer.json').write_text('{"alpha":0.05,"beta":0.95}')
    def drive(gate):
        p=subprocess.Popen([str(exe),'--print'],cwd=cwd,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True)
        gate.wait()
        out,err=p.communicate(q)
        return p.returncode,err
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        for batch in range(80):
            gate=threading.Barrier(8)
            results=list(pool.map(drive,[gate]*8))
            for code,error in results:
                if code:
                    print('Simultaneous inference failure',batch,code,error,flush=True)
                    sys.exit(1)
    receipts=list(Path(cwd).glob('inference-receipt-*.txt'))
    assert len(receipts)==640 and all(p.read_text()==q for p in receipts)
    print('All 640 concurrent requests produced complete separate receipts.')
