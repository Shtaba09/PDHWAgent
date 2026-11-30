import sys, tempfile, threading, unittest, json
from pathlib import Path
from urllib.request import Request,urlopen
from urllib.error import HTTPError
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'tools'))
from dev_server import Receiver, Store, ThreadingHTTPServer
class ReceiverTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.server=ThreadingHTTPServer(('127.0.0.1',0),Receiver)
        self.server.store=Store(Path(self.temp.name)/'test.sqlite');self.server.enrollment='enroll';self.server.policy_file=''
        self.thread=threading.Thread(target=self.server.serve_forever,daemon=True);self.thread.start();self.url='http://127.0.0.1:'+str(self.server.server_port)
    def tearDown(self):
        self.server.shutdown();self.server.server_close();self.thread.join();self.temp.cleanup()
    def post(self,path,body,key=''):
        req=Request(self.url+path,json.dumps(body).encode(),headers={'Content-Type':'application/json','Authorization':'Bearer '+key})
        with urlopen(req,timeout=3) as response:return json.load(response)
    def test_register_retry_rename_and_auth(self):
        body={'schemaVersion':1,'clientId':'A','displayName':'Каса 1','windowsName':'WIN1','registrationPassword':'wrong'}
        with self.assertRaises(HTTPError) as caught:self.post('/api/v1/agents/register',body,'wrong')
        self.assertEqual(caught.exception.code,401)
        body['registrationPassword']='enroll'
        key=self.post('/api/v1/agents/register',body)['clientKey']
        body['displayName']='Каса 2';self.assertEqual(key,self.post('/api/v1/agents/register',body,key)['clientKey'])
        with self.server.store.connect() as db:self.assertEqual(db.execute('select count(*) from agents').fetchone()[0],1)
    def test_idempotent_replay_and_monotonic_last_seen(self):
        key=self.post('/api/v1/agents/register',{'schemaVersion':1,'clientId':'B','displayName':'B','windowsName':'WINB','registrationPassword':'enroll'})['clientKey']
        body={'schemaVersion':1,'clientId':'B','eventId':'event1','observedUtc':'2026-10-14T10:00:00Z','components':[]}
        self.assertEqual(self.post('/api/v1/agents/telemetry',body,key)['acceptedEventId'],'event1');self.post('/api/v1/agents/telemetry',body,key)
        body['eventId']='event0';body['observedUtc']='2026-10-14T09:00:00Z';self.post('/api/v1/agents/telemetry',body,key)
        with self.server.store.connect() as db:
            self.assertEqual(db.execute('select count(*) from samples').fetchone()[0],2)
            self.assertEqual(db.execute('select last_seen from agents where id="B"').fetchone()[0],'2026-10-14T10:00:00Z')
    def test_full_smart_report_round_trip(self):
        key=self.post('/api/v1/agents/register',{'schemaVersion':1,'clientId':'SMART','displayName':'Disk PC','windowsName':'WIN','registrationPassword':'enroll'})['clientKey']
        report={'healthPercent':95,'healthBasis':'remaining endurance','attributes':[{'id':231,'current':95,'raw':'2'}],'raw':{'unknown_vendor_field':{'raw_value':123456789},'nvme_smart_health_information_log':{'percentage_used':5,'media_errors':12}}}
        body={'schemaVersion':1,'clientId':'SMART','eventId':'smart1','observedUtc':'2026-10-14T10:00:00Z','components':[{'id':'disk:S1','kind':'disk','smart':report}]}
        self.post('/api/v1/agents/telemetry',body,key)
        with self.server.store.connect() as db:
            stored=json.loads(db.execute('select data from samples where event_id="smart1"').fetchone()[0])
            self.assertEqual(stored['components'][0]['smart'],report)
    def test_unicode_registration_password_and_personal_key(self):
        self.server.enrollment='Мій пароль для ПК! 2026'
        body={'schemaVersion':1,'clientId':'UA','displayName':'Каса','windowsName':'WIN','registrationPassword':'Мій пароль для ПК! 2026'}
        key=self.post('/api/v1/agents/register',body)['clientKey']
        body['registrationPassword']='incorrect'
        with self.assertRaises(HTTPError) as caught:self.post('/api/v1/agents/register',body)
        self.assertEqual(caught.exception.code,401)
        self.assertEqual(self.post('/api/v1/agents/register',body,key)['clientKey'],key)
        with self.server.store.connect() as db:self.assertEqual(db.execute('select count(*) from agents where id="UA"').fetchone()[0],1)
    def test_health_and_reject_unregistered(self):
        with urlopen(self.url+'/api/v1/health') as response:self.assertEqual(json.load(response)['schemaVersion'],1)
        with self.assertRaises(HTTPError) as caught:self.post('/api/v1/agents/telemetry',{'schemaVersion':1,'clientId':'unknown','eventId':'x','observedUtc':'x'},'')
        self.assertEqual(caught.exception.code,401)
if __name__=='__main__':unittest.main()