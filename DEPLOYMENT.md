# FleetLedger — Production Deployment & Operations Guide

This guide details the end-to-end production deployment, configuration, security hardening, and operational procedures for **FleetLedger** as a responsive Web Application and Progressive Web App (PWA).

This replaces all previous Windows desktop (`.exe`) deployment documentation. FleetLedger now operates with a centralized ASP.NET Core 8 Web server and MySQL database, serving desktop browsers, Android tablets, and Android smartphones.

---

## 1. Architecture Overview

```
                      +------------------------------------------+
                      |         Fleet/Vehicle Owner              |
                      |   Desktop Browser / Android Phone / Tab  |
                      +--------------------+---------------------+
                                           |
                                      HTTPS / WSS
                                           |
                                           v
                             +----------------------------+
                             |   Reverse Proxy (Nginx)    |
                             |   Let's Encrypt SSL/TLS    |
                             +-------------+--------------+
                                           |
                                  Kestrel (127.0.0.1:5000)
                                           |
                                           v
       +-----------------------------------------------------------------------+
       | FleetLedger Web Application (ASP.NET Core 8)                         |
       |  - PWA Manifest & Multi-tier Service Worker                           |
       |  - Responsive Mobile/Desktop UI                                       |
       |  - 17 Business Modules & RESTful Financial APIs                       |
       |  - Automated Daily Backup Worker (BackupHostedService)                |
       +-------------------+-------------------------------+-------------------+
                           |                               |
                     Private Network                       |
                           |                               v
                           v                +----------------------------------+
          +----------------------------------+   | Dedicated Server Backup Storage  |
          | MySQL Server 8.0+               |   | (/var/backups/fleetledger)       |
          |  - fleetledgerdb (utf8mb4)       |   |  - Automated Daily Archives      |
          |  - Isolated database user       |   |  - Pre-Restore Safety Snapshots  |
          +----------------------------------+   +----------------------------------+
```

---

## 2. Server Requirements

### Recommended Hardware Specs
* **Operating System**: Ubuntu 22.04 / 24.04 LTS (recommended) or Windows Server 2022+
* **CPU**: 2 vCPUs minimum (4 vCPUs recommended for multi-vehicle reporting)
* **RAM**: 4 GB minimum (8 GB recommended for combined MySQL + App server)
* **Storage**: 40 GB+ SSD / NVMe (with dedicated or partitioned backup volume)
* **Networking**: Public static IPv4 / IPv6, domain name configured with DNS A/AAAA records pointing to the host.

### Software Prerequisites (Linux Ubuntu Example)
```bash
# Update package lists
sudo apt update && sudo apt upgrade -y

# Install .NET 8 Runtime and ASP.NET Core Runtime
sudo apt install -y dotnet-runtime-8.0 aspnetcore-runtime-8.0

# Install MySQL Server, Nginx, and Certbot
sudo apt install -y mysql-server nginx certbot python3-certbot-nginx
```

---

## 3. Database Setup & Hardening

### 3.1 Network Isolation & Bind Address
Ensure MySQL only listens on localhost or an internal private VPC subnet.
In `/etc/mysql/mysql.conf.d/mysqld.cnf`:
```ini
[mysqld]
bind-address            = 127.0.0.1
mysqlx-bind-address     = 127.0.0.1
character-set-server    = utf8mb4
collation-server        = utf8mb4_unicode_ci
default-time-zone       = '+00:00'
```
Restart MySQL:
```bash
sudo systemctl restart mysql
```

### 3.2 Create Database and Isolated User
```sql
CREATE DATABASE fleetledgerdb CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Create dedicated non-root user
CREATE USER 'fleetledger_app'@'localhost' IDENTIFIED BY 'StrongGeneratedPasswordHere_123!';

-- Grant required permissions on application database
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX, REFERENCES ON fleetledgerdb.* TO 'fleetledger_app'@'localhost';

FLUSH PRIVILEGES;
```

---

## 4. Application Environment Configuration

FleetLedger reads its database configuration, encryption keys, and backup paths from environment variables.

### Required Environment Variables

| Variable | Description | Example Value |
| :--- | :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | Application environment mode | `Production` |
| `ASPNETCORE_URLS` | Kestrel listening socket/port | `http://127.0.0.1:5000` |
| `FLEETLEDGER_DB_HOST` | MySQL hostname or IP | `127.0.0.1` |
| `FLEETLEDGER_DB_PORT` | MySQL port | `3306` |
| `FLEETLEDGER_DB_NAME` | Database name | `fleetledgerdb` |
| `FLEETLEDGER_DB_USER` | MySQL database user | `fleetledger_app` |
| `FLEETLEDGER_DB_PASSWORD` | Database user password | `StrongGeneratedPasswordHere_123!` |
| `FLEETLEDGER_BACKUP_DIR` | Dedicated storage for `.flb` archives | `/var/backups/fleetledger` |
| `FLEETLEDGER_DATA_KEY` | 32-byte Base64 AES-256 master key | `Generate with openssl rand -base64 32` |

> [!IMPORTANT]
> **Backup Storage Isolation**: `FLEETLEDGER_BACKUP_DIR` MUST NOT be inside the web application directory (`/var/www/fleetledger`). Backups must reside on a separate directory or mounted backup disk (e.g. `/var/backups/fleetledger`) with permissions restricted to the `fleetledger` service user.

Create the backup directory and assign ownership:
```bash
sudo mkdir -p /var/backups/fleetledger
sudo useradd -r -s /bin/false fleetledger
sudo chown -R fleetledger:fleetledger /var/backups/fleetledger
sudo chmod 700 /var/backups/fleetledger
```

Generate a secure master data key:
```bash
openssl rand -base64 32
```

---

## 5. Publishing & Service Deployment

### 5.1 Publishing the Application
From your development workstation or CI/CD pipeline:
```bash
dotnet publish src/FleetLedger.Web/FleetLedger.Web.csproj -c Release -o ./publish
```

Transfer `./publish` to `/var/www/fleetledger` on your production server:
```bash
sudo mkdir -p /var/www/fleetledger
sudo cp -r ./publish/* /var/www/fleetledger/
sudo chown -R fleetledger:fleetledger /var/www/fleetledger
```

### 5.2 Executing Migrations
On first deployment (and before each application upgrade):
```bash
cd /var/www/fleetledger
sudo -u fleetledger FLEETLEDGER_DB_HOST=127.0.0.1 \
  FLEETLEDGER_DB_PORT=3306 \
  FLEETLEDGER_DB_NAME=fleetledgerdb \
  FLEETLEDGER_DB_USER=fleetledger_app \
  FLEETLEDGER_DB_PASSWORD='StrongGeneratedPasswordHere_123!' \
  FLEETLEDGER_DATA_KEY='<YourBase64Key>' \
  ASPNETCORE_ENVIRONMENT=Production \
  dotnet FleetLedger.Web.dll --migrate
```

### 5.3 Initial Admin Account Creation
On first boot, if no users exist in the database, the system will initialize a default administrator account:
* **Default Username**: `admin`
* **Default Temporary Password**: `Admin@123`

Log in immediately after initial deployment to change this password in **Settings -> Security**.

### 5.4 Systemd Service Setup
Create `/etc/systemd/system/fleetledger.service`:
```ini
[Unit]
Description=FleetLedger Web & PWA Service
After=network.target mysql.service

[Service]
WorkingDirectory=/var/www/fleetledger
ExecStart=/usr/bin/dotnet /var/www/fleetledger/FleetLedger.Web.dll
Restart=always
RestartSec=10
KillSignal=SIGINT
SyslogIdentifier=fleetledger
User=fleetledger
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=ASPNETCORE_URLS=http://127.0.0.1:5000
Environment=DOTNET_PRINT_TELEMETRY_MESSAGE=false
Environment=FLEETLEDGER_DB_HOST=127.0.0.1
Environment=FLEETLEDGER_DB_PORT=3306
Environment=FLEETLEDGER_DB_NAME=fleetledgerdb
Environment=FLEETLEDGER_DB_USER=fleetledger_app
Environment=FLEETLEDGER_DB_PASSWORD=StrongGeneratedPasswordHere_123!
Environment=FLEETLEDGER_BACKUP_DIR=/var/backups/fleetledger
Environment=FLEETLEDGER_DATA_KEY=YourGeneratedBase64KeyHere=

[Install]
WantedBy=multi-user.target
```

Enable and start the service:
```bash
sudo systemctl daemon-reload
sudo systemctl enable fleetledger
sudo systemctl start fleetledger
sudo systemctl status fleetledger
```

---

## 6. Nginx & HTTPS Configuration

### 6.1 Nginx Reverse Proxy Configuration
Create `/etc/nginx/sites-available/fleetledger.conf`:
```nginx
server {
    listen 80;
    listen [::]:80;
    server_name fleet.yourdomain.com;

    # Redirect all plain HTTP to HTTPS
    return 301 https://$host$request_uri;
}

server {
    listen 443 ssl http2;
    listen [::]:443 ssl http2;
    server_name fleet.yourdomain.com;

    # SSL Certificates managed by Certbot
    ssl_certificate /etc/letsencrypt/live/fleet.yourdomain.com/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/fleet.yourdomain.com/privkey.pem;
    include /etc/letsencrypt/options-ssl-nginx.conf;
    ssl_dhparam /etc/letsencrypt/ssl-dhparams.pem;

    # Security Headers
    add_header X-Frame-Options "DENY" always;
    add_header X-Content-Type-Options "nosniff" always;
    add_header X-XSS-Protection "1; mode=block" always;
    add_header Referrer-Policy "strict-origin-when-cross-origin" always;
    add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;

    # Client upload body limit for document/photo attachments
    client_max_body_size 25M;

    location / {
        proxy_pass         http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header   Upgrade $http_upgrade;
        proxy_set_header   Connection keep-alive;
        proxy_set_header   Host $host;
        proxy_cache_bypass $http_upgrade;
        proxy_set_header   X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header   X-Forwarded-Proto $scheme;
    }

    # Static Assets & PWA Cache Optimizations
    location ~* \.(webmanifest|ico|png|svg|css|js)$ {
        proxy_pass         http://127.0.0.1:5000;
        proxy_set_header   Host $host;
        expires 7d;
        add_header Cache-Control "public, no-transform";
    }

    # Service Worker must NOT be cached by browser reverse proxy
    location = /service-worker.js {
        proxy_pass         http://127.0.0.1:5000;
        proxy_set_header   Host $host;
        expires -1;
        add_header Cache-Control "no-store, no-cache, must-revalidate, proxy-revalidate, max-age=0";
    }
}
```

Enable site and obtain Let's Encrypt certificate:
```bash
sudo ln -s /etc/nginx/sites-available/fleetledger.conf /etc/nginx/sites-enabled/
sudo certbot --nginx -d fleet.yourdomain.com
sudo nginx -t
sudo systemctl reload nginx
```

---

## 7. Progressive Web App (PWA) Client Setup

FleetLedger is configured as a fully installable PWA for the fleet owner across Desktop, Tablet, and Mobile devices.

### 7.1 Accessing and Installing on Windows Desktop / Laptop
1. Open Google Chrome or Microsoft Edge and navigate to `https://fleet.yourdomain.com`.
2. Notice the **Install** icon in the right side of the address bar, or click the **"Install App"** button inside the FleetLedger header banner.
3. Click **Install**.
4. FleetLedger will open in its own dedicated, borderless application window with full desktop multitasking and taskbar integration.

### 7.2 Accessing and Installing on Android Phones & Tablets
1. Open Google Chrome on your Android smartphone or tablet.
2. Navigate to `https://fleet.yourdomain.com`.
3. An installation banner **"Install FleetLedger"** will appear automatically at the top of the screen. Alternatively, tap the Chrome menu (three dots) and tap **"Add to Home screen"** or **"Install app"**.
4. Tap **Install**. The FleetLedger emerald matatu icon will appear on your Android home screen and app launcher.
5. Opening the app launches a full-screen, native-feeling app experience without the browser address bar. The interface automatically adapts:
   - **Phones**: Thumb-friendly bottom navigation bar, collapsable slide-over navigation drawer, card-based responsive tables, 44px+ touch targets.
   - **Tablets**: Multi-column dashboard, flexible KPI cards, landscape/portrait orientation support (`orientation: any`).

---

## 8. Backup Management & Disaster Recovery

### 8.1 Automated Daily Backups
The integrated `BackupHostedService` automatically triggers an encrypted, checksum-verified `.flb` backup snapshot every night at **02:00 UTC** (or configured interval).
Backups are saved to:
```
/var/backups/fleetledger/fleetledger_backup_YYYYMMDD_HHMMSS.flb
```

### 8.2 Pre-Restore Safety Snapshot
Whenever a database restoration is initiated (via web UI or CLI):
1. The system creates a mandatory **safety snapshot** of the active database before any overwrite begins.
2. If any step of the restoration or migration fails, the system automatically rolls back to this safety snapshot.
3. Both the original safety snapshot and target restoration file are archived.

### 8.3 Offsite Backup Replication Script
To guarantee disaster recovery in the event of hardware or data center failure, configure automated offsite synchronization (e.g. AWS S3, Cloudflare R2, or remote SFTP).

Create `/usr/local/bin/fleetledger-offsite-backup.sh`:
```bash
#!/bin/bash
set -e

BACKUP_DIR="/var/backups/fleetledger"
REMOTE_DEST="s3://your-secure-bucket/fleetledger-backups"

# Sync backups older than 5 minutes to offsite S3 bucket
aws s3 sync "$BACKUP_DIR" "$REMOTE_DEST" --delete

# Retain local backups for 30 days
find "$BACKUP_DIR" -type f -name "*.flb" -mtime +30 -delete
```

Make executable and add to crontab:
```bash
sudo chmod +x /usr/local/bin/fleetledger-offsite-backup.sh
sudo crontab -e
# Add line:
# 30 2 * * * /usr/local/bin/fleetledger-offsite-backup.sh > /var/log/fleetledger-backup-sync.log 2>&1
```

---

## 9. Operations & Troubleshooting

### Viewing Real-Time Logs
```bash
# View application systemd logs
sudo journalctl -u fleetledger -f -o cat

# View Nginx access and error logs
sudo tail -f /var/log/nginx/access.log
sudo tail -f /var/log/nginx/error.log
```

### Applying Application Updates (Zero-Downtime Deployment)
1. Publish new release: `dotnet publish -c Release -o /var/www/fleetledger-new`
2. Run database migrations: `cd /var/www/fleetledger-new && sudo -u fleetledger dotnet FleetLedger.Web.dll --migrate`
3. Swap release directory:
   ```bash
   sudo systemctl stop fleetledger
   sudo rm -rf /var/www/fleetledger-old
   sudo mv /var/www/fleetledger /var/www/fleetledger-old
   sudo mv /var/www/fleetledger-new /var/www/fleetledger
   sudo chown -R fleetledger:fleetledger /var/www/fleetledger
   sudo systemctl start fleetledger
   ```
4. Verify service health:
   ```bash
   curl -I https://fleet.yourdomain.com
   ```
5. Clients running the PWA will detect the updated service worker version (`fleetledger-v1.0.1`), purge old static caches, and prompt the user to refresh seamlessly.
