FROM postgres:18-bookworm
RUN apt-get update && apt-get install -y --no-install-recommends python3 python3-cryptography python3-psycopg tzdata && rm -rf /var/lib/apt/lists/*
WORKDIR /opt/backup
COPY --chmod=0444 package.py worker.py drive.py ./
USER 1654:1654
ENTRYPOINT ["python3","-B","worker.py"]
