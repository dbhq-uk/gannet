# Byparr for gannet: the upstream image pinned by digest (release v3.1.1), plus one patch that reports the
# page's real HTTP status. Byparr is GPL-3.0 (https://github.com/ThePhaseless/Byparr), and so is this folder
# (COPYING). See README.md.
FROM ghcr.io/thephaseless/byparr:3.1.1@sha256:c66fa161187b8fa527bfad7eefa2647ea1c553f77df68cbffd6fe83366d1787b

USER root
COPY apply_patch.py /tmp/apply_patch.py
RUN /app/.venv/bin/python /tmp/apply_patch.py && rm /tmp/apply_patch.py
USER 1000
