"""Loopback-only synthetic integration test. Generates disposable certificates."""
import concurrent.futures
import json
import os
import pathlib
import socket
import ssl
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import uuid

def sh(*args, cwd):
    return subprocess.check_output(args, cwd=cwd, stderr=subprocess.DEVNULL).decode()

def run(dotnet, assembly):
    with tempfile.TemporaryDirectory(prefix='neos-lan-demo-') as tmp:
        tmp = pathlib.Path(tmp)
        names = ('server', 'a', 'b', 'reader', 'research')
        hashes = {}
        for n in names:
            args=['openssl','req','-x509','-newkey','rsa:2048','-nodes','-sha256','-days','1',
                  '-subj','/CN='+('localhost' if n=='server' else 'DEMO-'+n)]
            if n=='server':args+=['-addext','subjectAltName=DNS:localhost,IP:127.0.0.1']
            sh(*args,'-keyout',n+'.key','-out',n+'.pem',cwd=tmp)
            hashes[n]=sh('openssl','x509','-noout','-fingerprint','-sha256','-in',n+'.pem',cwd=tmp).strip().split('=')[-1].replace(':','')
        sh('openssl','pkcs12','-export','-in','server.pem','-inkey','server.key','-out','server.pfx','-passout','pass:',cwd=tmp)
        with socket.socket() as sock:
            sock.bind(('127.0.0.1',0))
            port=sock.getsockname()[1]
        cfg = {'address':'127.0.0.1','port':port,'database':str(tmp/'neos-demo.sqlite'),
               'serverPfx':str(tmp/'server.pfx'),
               'people':[{'fingerprint':hashes[n],'actor':'DEMO-'+n,'role':role,'export':n=='a'}
                         for n,role in [('a','admin'),('b','clinical'),('reader','read'),('research','research')]]}
        (tmp/'config.json').write_text(json.dumps(cfg))
        contexts={}
        for n in (*names[1:],None):
            ctx=ssl.create_default_context(cafile=str(tmp/'server.pem'))
            if n:ctx.load_cert_chain(tmp/(n+'.pem'),tmp/(n+'.key'))
            contexts[n]=ctx
        def call(n, op, **args):
            req=urllib.request.Request(f'https://localhost:{port}/neos/demo', data=json.dumps(dict(op=op,**args)).encode(),
                                       headers={'Content-Type':'application/json'},method='POST')
            session=urllib.request.build_opener(urllib.request.ProxyHandler({}),urllib.request.HTTPSHandler(context=contexts[n]))
            try:
                with session.open(req,timeout=4) as r: return r.status,json.load(r)
            except urllib.error.HTTPError as ex: return ex.code,None
        with open(tmp/'server.log','wb') as log:
            proc=subprocess.Popen([dotnet,assembly,str(tmp/'config.json')],stdout=log,stderr=log)
            try:
                for _ in range(50):
                    try:
                        assert call('a','version')[0]==200
                        break
                    except OSError:
                        if proc.poll() is not None:raise
                        time.sleep(.15)
                else:raise RuntimeError('Testserver nicht bereit')
                base=call('a','read',table='appointments')[1]
                row=dict(zip(base['columns'],base['rows'][0]))
                fields={k:None if row[k] is None else str(row[k]) for k in
                        ('day','start','minutes','case_id','area_id','staff_id','type_id','status','notes')}
                assert call('b','read',table='appointments')[1]==base
                print('OK Zwei Clients lesen denselben Startzustand')
                args=dict(table='appointments',id=row['id'],rev=row['rev'])
                with concurrent.futures.ThreadPoolExecutor(2) as pool:
                    f1=pool.submit(call,'a','save',**args,operationId=str(uuid.uuid4()),fields=dict(fields,status='Laufend'))
                    f2=pool.submit(call,'b','save',**args,operationId=str(uuid.uuid4()),fields=dict(fields,status='Abgesagt'))
                    assert sorted([f1.result()[0],f2.result()[0]])==[200,409]
                print('OK Simultanänderung: ein Commit und ein HTTP 409')
                synced=call('a','read',table='appointments')[1]
                assert synced!=base and call('b','read',table='appointments')[1]==synced
                print('OK Nachfolgende Reads konsistent')
                assert call('reader','read',table='appointments')[0]==200
                assert call('reader','save',**args,fields=fields)[0]==403
                assert call('b','audit')[0]==403 and call('a','audit')[0]==200
                print('OK Schreib- und Audit-Rechte serverseitig getrennt')
                assert call('reader','read',table='interventions')[0]==403
                assert call('research','read',table='patients')[0]==403
                dp=call('research','research')
                assert dp[0]==200 and dp[1]['columns']==['Zeitraum','Interventionen','Materialeinheiten']
                assert dp[1]['rows']==[]
                print('OK Forschungsrolle sieht keine Einzelzeilen; kleine Fallzahlen unterdrückt')
                assert call('b','export')[0]==403
                assert call('a','export')[0]==200
                assert any(row[2]=='Export erzeugt' for row in call('a','audit')[1]['rows'])
                print('OK Exportrecht eigenständig geprüft und Export protokolliert')
                request_id=str(uuid.uuid4())
                new=dict(fields,start='14:00')
                prev_count=len(call('a','read',table='appointments')[1]['rows'])
                assert call('a','save',table='appointments',fields=new)[0]==400
                params=dict(table='appointments',operationId=request_id,fields=new)
                with concurrent.futures.ThreadPoolExecutor(2) as pool:
                    r1=pool.submit(call,'a','save',**params)
                    r2=pool.submit(call,'a','save',**params)
                    assert [r1.result()[0],r2.result()[0]]==[200,200]
                assert len(call('a','read',table='appointments')[1]['rows'])==prev_count+1
                assert call('a','save',table='appointments',operationId=request_id,fields=dict(new,start='15:00'))[0]==409
                print('OK Wiederholung erzeugt keine Dublette; ID darf Inhalt nicht wechseln')

                views=[{'table':x} for x in ('appointments','patients','interventions','areas','cases','consents','staff','types')]
                started=time.monotonic()
                status,payload=call('reader','views',views=views)
                elapsed=(time.monotonic()-started)*1000
                assert status==200 and len(payload)==8
                assert all(not x['mayWrite'] for x in payload)
                assert [x for x in payload if x['key']['table']=='interventions'][0]['payload'] is None
                assert 'dob' not in [x for x in payload if x['key']['table']=='patients'][0]['payload']['columns']
                print(f'OK Acht LAN-Ansichten in einer TLS-Anfrage ({elapsed:.1f} ms Loopback, synthetisch)')
                refreshed=call('a','read',table='appointments')[1]
                row=dict(zip(refreshed['columns'],refreshed['rows'][0]))
                block=[dict(id=row['id'], revision=row['rev'], values={'notes':'DEMO Block'})]
                data=dict(table='appointments', operationId=str(uuid.uuid4()), batch=block)
                assert call('reader','batch',**data)[0]==403
                assert call('a','batch',**data)==(200,1)
                assert call('a','batch',**data)==(200,1)
                after_block=call('a','read',table='appointments')[1]
                actual=dict(zip(after_block['columns'],after_block['rows'][0]))
                assert actual['rev']==row['rev']+1 and actual['notes']=='DEMO Block'
                print('OK LAN-Block hat eigene Rechte und einmalige Revision')
                try:
                    code,_=call(None,'version')
                    assert code in (401,403),code
                except (OSError,ConnectionError):pass
                print('OK Anonym kein Zugriff')
            except Exception:
                print((tmp/'server.log').read_text(errors='replace'),file=sys.stderr)
                raise
            finally:
                proc.terminate();proc.wait(timeout=10)
if __name__=='__main__':run(sys.argv[1],str(pathlib.Path(sys.argv[2]).absolute()))
