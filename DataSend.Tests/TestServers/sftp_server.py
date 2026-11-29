"""SFTP-Server fuer die Integrationstests (paramiko).

Aufruf: python sftp_server.py <Ordner> <Port>
Benutzer "u", Passwort "p". Der Server-Schluessel entsteht bei jedem Start neu.
"""
import os
import socket
import sys
import threading
import time

import paramiko
from paramiko import (AUTH_FAILED, AUTH_SUCCESSFUL, OPEN_SUCCEEDED, SFTP_OK, ServerInterface,
                      SFTPAttributes, SFTPHandle, SFTPServer, SFTPServerInterface)

ROOT = os.path.abspath(sys.argv[1])
PORT = int(sys.argv[2])
HOST_KEY = paramiko.RSAKey.generate(2048)


class Server(ServerInterface):
    def check_auth_password(self, username, password):
        return AUTH_SUCCESSFUL if (username, password) == ("u", "p") else AUTH_FAILED

    def check_channel_request(self, kind, chanid):
        return OPEN_SUCCEEDED

    def get_allowed_auths(self, username):
        return "password"


class Handle(SFTPHandle):
    def stat(self):
        try:
            return SFTPAttributes.from_stat(os.fstat(self.readfile.fileno()))
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)

    def chattr(self, attr):
        return SFTP_OK


class Files(SFTPServerInterface):
    def _real(self, path):
        return ROOT + self.canonicalize(path).replace("/", os.sep)

    def list_folder(self, path):
        real = self._real(path)
        try:
            result = []
            for name in os.listdir(real):
                attr = SFTPAttributes.from_stat(os.stat(os.path.join(real, name)))
                attr.filename = name
                result.append(attr)
            return result
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)

    def stat(self, path):
        try:
            return SFTPAttributes.from_stat(os.stat(self._real(path)))
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)

    lstat = stat

    def open(self, path, flags, attr):
        real = self._real(path)
        try:
            fd = os.open(real, flags | getattr(os, "O_BINARY", 0), 0o666)
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)
        if flags & os.O_WRONLY:
            mode = "ab" if flags & os.O_APPEND else "wb"
        elif flags & os.O_RDWR:
            mode = "a+b" if flags & os.O_APPEND else "r+b"
        else:
            mode = "rb"
        try:
            f = os.fdopen(fd, mode)
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)
        handle = Handle(flags)
        handle.filename = real
        handle.readfile = f
        handle.writefile = f
        return handle

    def _do(self, action, *paths):
        try:
            action(*[self._real(p) for p in paths])
        except OSError as e:
            return SFTPServer.convert_errno(e.errno)
        return SFTP_OK

    def remove(self, path):
        return self._do(os.remove, path)

    def rename(self, oldpath, newpath):
        return self._do(os.rename, oldpath, newpath)

    def posix_rename(self, oldpath, newpath):
        return self._do(os.replace, oldpath, newpath)

    def mkdir(self, path, attr):
        return self._do(os.mkdir, path)

    def rmdir(self, path):
        return self._do(os.rmdir, path)

    def chattr(self, path, attr):
        return SFTP_OK


def serve(connection):
    transport = paramiko.Transport(connection)
    transport.add_server_key(HOST_KEY)
    transport.set_subsystem_handler("sftp", SFTPServer, Files)
    try:
        transport.start_server(server=Server())
        while transport.is_active():
            time.sleep(0.2)
    except Exception:
        pass
    finally:
        transport.close()


listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
listener.bind(("127.0.0.1", PORT))
listener.listen(10)
while True:
    conn, _ = listener.accept()
    threading.Thread(target=serve, args=(conn,), daemon=True).start()
