## Shell Scripts

### Docker Mounts From Git Bash Turn Off Path Conversion
A repository script that calls `docker run -v` exports `MSYS_NO_PATHCONV=1` and passes the host side of the mount as `pwd -W`, falling back to `pwd` where `-W` does not exist (`{ pwd -W 2>/dev/null || pwd; }`). Git Bash on Windows otherwise rewrites the container-side path (`/liquibase/changelog-root`) into a Windows path, and the mount silently points at the wrong place. If the same script later calls a launcher that relies on Git Bash path conversion, it unsets the variable first.

This covers `scripts/migrate-db` and any later script that mounts a host path into a container. A script that only reaches Docker through `docker compose` with no mount of its own, as `scripts/reset-demo-data` does with SQL on standard input, needs neither.
