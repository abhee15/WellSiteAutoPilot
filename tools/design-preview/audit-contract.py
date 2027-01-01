"""Fails when the pages, as the reviews before this one opened them, were drawn from data the real Server could not send.

The mock checks every answer against the Server's API document and notes every endpoint a page asked for that it only
answered with its catch-all empty list (see mock-contract.mjs). Run this after the page reviews, so every page, tab and
record they opened has been asked for. Usage: audit-contract.py BEFORE_URL AFTER_URL. Only the AFTER build is checked.
"""
import json
import sys
import urllib.request
from urllib.parse import urlparse

BASE = sys.argv[2].rstrip('/')
assert urlparse(BASE).hostname in ('127.0.0.1', 'localhost'), 'Use local mocks only'

with urllib.request.urlopen(f'{BASE}/__mock/contract', timeout=10) as response:
    report = json.load(response)

failures = []
if not report['checked']:
    failures.append('The mock found no API document: build the Server first (artifacts/openapi/v1/server.json).')
failures += report['problems']
failures += [f'GET {path}: a page asked for it and the mock has no answer of its own; add one to mock-server.mjs'
             for path in report['unmocked']]
if failures:
    print('Preview data differs from the Server API:')
    print('\n'.join(f'  {line}' for line in failures))
    sys.exit(1)
print('Preview data matches the Server API on every endpoint the pages asked for')
