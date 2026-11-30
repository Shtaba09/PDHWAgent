#!/usr/bin/env python3
"""Reference API receiver for agent integration, without Telegram; standard library only."""
import argparse
import json
import os
import secrets
import sqlite3
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

class Store:
    def __init__(self, path):
        self.path = str(path)
        with self.connect() as db:
            db.execute('CREATE TABLE IF NOT EXISTS agents (id TEXT PRIMARY KEY, name TEXT, windows_name TEXT, client_key TEXT, last_seen TEXT)')
            db.execute('CREATE TABLE IF NOT EXISTS samples (event_id TEXT PRIMARY KEY, client_id TEXT, observed_utc TEXT, data TEXT)')
    def connect(self):
        return sqlite3.connect(self.path, timeout=10)
    def register(self, body, token, enrollment):
        client_id = body['clientId']
        with self.connect() as db:
            existing = db.execute('SELECT client_key FROM agents WHERE id=?', (client_id,)).fetchone()
            password = body.get('registrationPassword', '')
            if not isinstance(password, str): raise ValueError('Invalid registration password')
            password_matches = secrets.compare_digest(password.encode('utf-8'), enrollment.encode('utf-8'))
            key_matches = existing and secrets.compare_digest(token.encode('utf-8'), existing[0].encode('utf-8'))
            if enrollment and not password_matches and not key_matches:
                raise PermissionError('Invalid registration password/client key')
            key = existing[0] if existing else secrets.token_urlsafe(32)
            db.execute('INSERT INTO agents(id,name,windows_name,client_key) VALUES(?,?,?,?) ON CONFLICT(id) DO UPDATE SET name=excluded.name, windows_name=excluded.windows_name', (client_id, body['displayName'], body['windowsName'], key))
            return {'clientKey': key}
    def sample(self, body, token):
        with self.connect() as db:
            row = db.execute('SELECT client_key FROM agents WHERE id=?', (body['clientId'],)).fetchone()
            if not row or token != row[0]:
                raise PermissionError('Register first or provide the client key')
            db.execute('INSERT OR IGNORE INTO samples VALUES(?,?,?,?)', (body['eventId'],body['clientId'],body['observedUtc'],json.dumps(body, ensure_ascii=False)))
            # Buffered old samples must never move last_seen backwards.
            db.execute('UPDATE agents SET last_seen=CASE WHEN last_seen IS NULL OR last_seen<? THEN ? ELSE last_seen END WHERE id=?', (body['observedUtc'],body['observedUtc'],body['clientId']))
            return {'acceptedEventId':body['eventId']}

class Receiver(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        print('%s %s' % (self.address_string(), fmt % args))
    def reply(self, status, body):
        data = json.dumps(body, ensure_ascii=False).encode('utf-8')
        self.send_response(status); self.send_header('Content-Type','application/json; charset=utf-8'); self.send_header('Content-Length',str(len(data))); self.end_headers(); self.wfile.write(data)
    def do_GET(self):
        self.reply(200, {'schemaVersion':1,'service':'Hardware Receiver'}) if self.path == '/api/v1/health' else self.reply(404,{'error':'Not found'})
    def do_POST(self):
        try:
            length = int(self.headers.get('Content-Length','0'))
            if length <= 0 or length > 4*1024*1024:
                return self.reply(413,{'error':'Invalid payload size'})
            body = json.loads(self.rfile.read(length))
            if body.get('schemaVersion') != 1 or not isinstance(body.get('clientId'),str) or not body['clientId']:
                return self.reply(400,{'error':'Invalid schema/clientId'})
            token = self.headers.get('Authorization','').removeprefix('Bearer ')
            if self.path == '/api/v1/agents/register':
                reply = self.server.store.register(body, token, self.server.enrollment)
            elif self.path == '/api/v1/agents/telemetry':
                reply = self.server.store.sample(body, token)
            else:
                return self.reply(404,{'error':'Not found'})
            policies = json.loads(Path(self.server.policy_file).read_text()) if self.server.policy_file and Path(self.server.policy_file).exists() else {}
            # policies.json maps clientId -> policy. UI/Telegram editor will be added later.
            reply['policy'] = policies.get(body['clientId'],{'revision':'local-defaults-v1','thresholds':{}})
            self.reply(200,reply)
        except PermissionError as exc:
            self.reply(401,{'error':str(exc)})
        except (ValueError,KeyError,TypeError):
            self.reply(400,{'error':'Invalid request'})
        except Exception:
            self.reply(500,{'error':'Receiver internal error'})

def main():
    parser=argparse.ArgumentParser(); parser.add_argument('--host',default='127.0.0.1'); parser.add_argument('--port',type=int,default=8080); parser.add_argument('--db',default='agent-dev.sqlite'); parser.add_argument('--policies',default='policies.json')
    args=parser.parse_args(); server=ThreadingHTTPServer((args.host,args.port),Receiver)
    server.store=Store(args.db); server.enrollment=os.environ.get('HARDWARE_AGENT_REGISTRATION_PASSWORD', os.environ.get('VHA_ENROLLMENT_TOKEN','')); server.policy_file=args.policies
    print('Reference receiver on %s:%s' % (args.host,args.port)); server.serve_forever()
if __name__=='__main__': main()