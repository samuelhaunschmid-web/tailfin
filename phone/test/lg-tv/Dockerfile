# Stands in for an LG TV in Developer Mode: its SSH server with the old
# algorithms, its key server, and a message bus that unpacks packages.
FROM node:22-bookworm-slim
RUN apt-get update -qq && apt-get install -y -qq openssh-server binutils >/dev/null && rm -rf /var/lib/apt/lists/*
RUN sed -i /sftp/d /etc/ssh/sshd_config && useradd -m -s /bin/sh prisoner && mkdir -p /run/sshd /media/developer/apps /media/developer/temp /var/luna/preferences /home/prisoner/.ssh \
 && chown -R prisoner /media/developer /home/prisoner \
 && ssh-keygen -q -t rsa -b 2048 -m PEM -N A1B2C3 -f /webos_rsa && cp /webos_rsa.pub /home/prisoner/.ssh/authorized_keys \
 && chmod 644 /webos_rsa && head -4 /webos_rsa && printf 0123456789abcdef0123456789abcdef > /var/luna/preferences/devmode_enabled
COPY luna-send-pub /usr/bin/luna-send-pub
CMD node -e 'require("http").createServer((q,r)=>q.url=="/webos_rsa"?r.end(require("fs").readFileSync("/webos_rsa")):(r.statusCode=404,r.end())).listen(9991)' & \
 exec /usr/sbin/sshd -D -e -p 9922 -o HostKeyAlgorithms=ssh-rsa -o PubkeyAcceptedAlgorithms=ssh-rsa \
 -o KexAlgorithms=diffie-hellman-group14-sha1,ecdh-sha2-nistp256 -o Ciphers=aes128-ctr,aes256-ctr -o MACs=hmac-sha2-256,hmac-sha1
