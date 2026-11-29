"""FTP- bzw. FTPS-Server fuer die Integrationstests (pyftpdlib).

Aufruf: python ftp_server.py <Ordner> <Port> [<PEM-Datei mit Schluessel und Zertifikat>]
Benutzer "u", Passwort "p". Mit PEM-Datei verlangt der Server TLS (explizit).
"""
import sys

from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler, TLS_FTPHandler
from pyftpdlib.servers import FTPServer

root, port = sys.argv[1], int(sys.argv[2])
authorizer = DummyAuthorizer()
authorizer.add_user("u", "p", root, perm="elradfmwMT")

if len(sys.argv) > 3:
    handler = TLS_FTPHandler
    handler.certfile = sys.argv[3]
    handler.tls_control_required = True
    handler.tls_data_required = True
else:
    handler = FTPHandler

handler.authorizer = authorizer
handler.passive_ports = range(port + 10, port + 40)
FTPServer(("127.0.0.1", port), handler).serve_forever()
