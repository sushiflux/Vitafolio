#!/bin/sh
# Container entrypoint. The container starts as root only to hand the data folder to the configured user, then runs the app without
# root rights (setpriv). PUID/PGID default to Unraid's nobody:users (99:100), the owner Unraid gives a new appdata folder; other hosts
# set their own. Started with --user (not root), it simply runs the app as that user.
# umask 077: the database, its write-ahead log, the keys and the backups are readable by the app user only (files 600, folders 700).
# Temporary files: the root file system is read-only and /tmp is a small RAM disk (64 MB), so uploads and the working copies of backups would
# fill it. The app gets a temp folder inside the data folder instead (ASPNETCORE_TEMP for buffered uploads, TMPDIR for everything else); it
# is emptied at every start, because nothing in it is worth keeping after a crash.
set -eu
umask 077

data_dir="${DATA_DIR:-/data}"
app="/app/Cv.Server.dll"
temp_dir="$data_dir/tmp"

# Empties the temp folder (leftovers of an interrupted upload or backup) and points the app at it; without write access it stays on /tmp
use_data_temp() {
    if mkdir -p "$temp_dir" 2>/dev/null && [ -w "$temp_dir" ]; then
        find "$temp_dir" -mindepth 1 -delete 2>/dev/null || true
        export ASPNETCORE_TEMP="$temp_dir" TMPDIR="$temp_dir"
    fi
}

if [ "$(id -u)" != "0" ]; then
    use_data_temp
    exec dotnet "$app" "$@"
fi

puid="${PUID:-99}"
pgid="${PGID:-100}"
case "$puid" in ''|*[!0-9]*) echo "PUID muss eine Zahl sein (ist: '$puid')." >&2; exit 1 ;; esac
case "$pgid" in ''|*[!0-9]*) echo "PGID muss eine Zahl sein (ist: '$pgid')." >&2; exit 1 ;; esac
# Leading zeros are dropped, so "00" is recognised as root below and setpriv gets the same plain number the checks saw
puid="${puid#"${puid%%[!0]*}"}"; puid="${puid:-0}"
pgid="${pgid#"${pgid%%[!0]*}"}"; pgid="${pgid:-0}"
if [ "$pgid" = "0" ]; then
    echo "PGID=0 (root-Gruppe) ist nicht erlaubt: die Anwendung laeuft nie mit Root-Rechten. Bitte eine normale Gruppen-ID setzen (Unraid: 100)." >&2
    exit 1
fi
if [ "$puid" = "0" ]; then
    echo "PUID=0 (root) ist nicht erlaubt: die Anwendung laeuft nie mit Root-Rechten. Bitte eine normale Benutzer-ID setzen (Unraid: 99)." >&2
    exit 1
fi

mkdir -p "$data_dir"
# The backup folder may be mounted separately (BACKUP_DIR); it gets the same owner. A template that sets BACKUP_DIR but whose folder mapping was
# left empty (Unraid) has nothing mounted there, and the read-only root file system refuses to create it: the start must not fail for that,
# the backups then go to their default place inside the data folder.
backup_dir="${BACKUP_DIR:-}"
if [ -n "$backup_dir" ] && ! mkdir -p "$backup_dir" 2>/dev/null; then
    echo "Hinweis: Der Sicherungsordner $backup_dir ist nicht eingebunden; die Sicherungen liegen im Datenordner ($data_dir/backups)." >&2
    unset BACKUP_DIR
    backup_dir=""
fi

# The temp folder exists before the ownership pass below, so it is handed to the app user together with the rest of the data folder
use_data_temp

# Hands a path (and, with "tree", everything below it) to the app user and closes it to group and others.
# Only what does not belong to the user yet is chowned - a full chown on every start would be slow on a big folder; data written by
# earlier versions may be readable by group and others, so only what is not private yet gets chmod.
# Symbolic links are never chmodded: chmod follows a link, so a link the app user placed in the folder would make this root pass change
# the mode of whatever it points to (and a dangling link would stop the start). chown -h changes only the link itself.
fix_owner() {
    depth="$1"
    path="$2"
    if [ "$depth" = "tree" ]; then
        find "$path" \( ! -user "$puid" -o ! -group "$pgid" \) -exec chown -h "$puid:$pgid" {} +
        find "$path" ! -type l -perm /077 -exec chmod go-rwx {} +
    else
        find "$path" -maxdepth 0 \( ! -user "$puid" -o ! -group "$pgid" \) -exec chown -h "$puid:$pgid" {} +
        find "$path" -maxdepth 0 ! -type l -perm /077 -exec chmod go-rwx {} +
    fi
}

# The data folder belongs to the app entirely
fix_owner tree "$data_dir"

# The backup folder is a host folder: only the folder itself and what the app writes into it are touched, never anything else that
# may lie next to it. These are the names of BackupService (the tiers recent, daily, uploaded; incoming for uploads in progress) and the
# two marker files of the backup schedule (.last-hash, .last-scheduled).
if [ -n "$backup_dir" ]; then
    fix_owner folder "$backup_dir"
    for name in recent daily uploaded incoming .last-hash .last-scheduled; do
        if [ -e "$backup_dir/$name" ] || [ -L "$backup_dir/$name" ]; then fix_owner tree "$backup_dir/$name"; fi
    done
fi

export HOME=/tmp
exec setpriv --reuid="$puid" --regid="$pgid" --clear-groups --no-new-privs -- dotnet "$app" "$@"
