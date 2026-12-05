#!/usr/bin/env python3
"""Drive two Polling/Tyto worker processes against the Testcontainers-owned Redis."""
import argparse
import asyncio
import os
from pathlib import Path
import tempfile
import uuid


class Gate:
    def __init__(self, target):
        self.target = target
        self.open = True
        self.edges = set()

    def cut(self):
        self.open = False
        for writer in list(self.edges):
            writer.close()

    async def accept(self, local_reader, local_writer):
        if not self.open:
            local_writer.close()
            return
        self.edges.add(local_writer)
        remote_writer = None
        tasks = []
        try:
            remote_reader, remote_writer = await asyncio.open_connection("127.0.0.1", self.target)
            if not self.open:
                return
            self.edges.add(remote_writer)

            async def copy(reader, writer):
                while data := await reader.read(65536):
                    writer.write(data)
                    await writer.drain()

            tasks = [asyncio.create_task(copy(local_reader, remote_writer)),
                     asyncio.create_task(copy(remote_reader, local_writer))]
            await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        except OSError:
            pass
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
            for writer in (local_writer, remote_writer):
                if writer is not None:
                    writer.close()
                    self.edges.discard(writer)


class Worker:
    def __init__(self, role, process):
        self.role = role
        self.process = process
        self.events = asyncio.Queue()
        self.trace = []
        self.pump = asyncio.create_task(self._read())

    async def _read(self):
        try:
            while line := await self.process.stdout.readline():
                line = line.decode("utf-8").strip()
                if not line.startswith("FIXTURE|"):
                    continue
                _, role, pid, seq, kind, detail = line.split("|", maxsplit=5)
                if role != self.role or int(pid) != self.process.pid or int(seq) != len(self.trace) + 1:
                    raise RuntimeError(f"invalid event envelope: {line}")
                event = (kind, detail)
                self.trace.append(event)
                print(line, flush=True)
                await self.events.put(event)
        finally:
            await self.events.put(None)

    async def command(self, text):
        self.process.stdin.write(f"{text}\n".encode())
        await self.process.stdin.drain()

    async def wait(self, expect):
        while True:
            event = await self.events.get()
            if event is None:
                await self.pump
                raise RuntimeError(f"{self.role} exited before {expect}")
            kind, detail = event
            if kind == expect:
                return detail

    async def stop(self):
        if self.process.returncode is None:
            self.process.kill()
        await self.process.wait()
        await asyncio.gather(self.pump, return_exceptions=True)


async def redis_ready(port, password):
    reader, writer = await asyncio.open_connection("127.0.0.1", port)
    try:
        writer.write(f"*2\r\n$4\r\nAUTH\r\n${len(password)}\r\n{password}\r\n*1\r\n$4\r\nPING\r\n".encode())
        await writer.drain()
        if await reader.readline() != b"+OK\r\n" or await reader.readline() != b"+PONG\r\n":
            raise RuntimeError("fixture Redis auth/identity probe failed")
    finally:
        writer.close()


async def scenario(args, mode):
    children = []
    port = args.port
    password = os.environ["POLLING454_FIXTURE_PASSWORD"]
    key = "polling454:" + uuid.uuid4().hex
    with tempfile.TemporaryDirectory(prefix="polling454-") as directory:
        gate = Gate(port)
        server = None
        try:
            await redis_ready(port, password)
            server = await asyncio.start_server(gate.accept, "127.0.0.1", 0)
            port_a = server.sockets[0].getsockname()[1]

            async def start(role, endpoint):
                env = dict(os.environ, POLLING454_FIXTURE_PASSWORD=password, POLLING454_FIXTURE_MODE=mode)
                p = await asyncio.create_subprocess_exec(str(args.dotnet), str(args.worker), role, str(endpoint), key,
                    env=env, cwd=directory, stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE)
                worker = Worker(role, p)
                children.append(worker)
                return worker

            earliest_acquisition = asyncio.get_running_loop().time()
            a = await start("A", port_a)
            await a.wait("acquired")
            await a.wait("work")
            b = await start("B", port)
            if a.process.pid == b.process.pid:
                raise RuntimeError("expected independent worker processes")
            await b.wait("contended")
            if any(kind == "acquired" for kind, _ in b.trace):
                raise RuntimeError("B acquired before the deliberate handover")

            if mode == "graceful":
                await a.command("stop")
                await a.wait("disposed-real-handle")
                await a.wait("stopped")
                if any(kind == "provider-loss" for kind, _ in a.trace):
                    raise RuntimeError("graceful scenario unexpectedly observed provider loss")
                await b.wait("acquired")
                # Earlier than even the earliest possible original TTL expiry. Slow machines
                # can fail this bound, but cannot mistake expiry for graceful release.
                if asyncio.get_running_loop().time() - earliest_acquisition >= 30:
                    raise RuntimeError("cannot distinguish graceful release from the initial TTL expiry")
                await b.wait("work")
            else:
                gate.cut()
                await a.wait("provider-loss")
                # The lost signal can arrive after the handler's cancellation event.
                if not any(kind == "work-canceled" for kind, _ in a.trace):
                    await a.wait("work-canceled")
                if not any(kind == "disposing" for kind, _ in a.trace):
                    await a.wait("disposing")
                await b.wait("acquired")
                await b.wait("work")
                gate.open = True
                await a.command("ping-store")
                await a.wait("store-restored")
                await a.command("allow-disposal")
                await a.wait("disposed-real-handle")
                await a.wait("contended")  # real competing acquire while B should still hold
                await a.command("status")
                if await a.wait("status") != "1,0":
                    raise RuntimeError("old worker started another tick after owned loss")
                await a.command("stop")
                await a.wait("stopped")

            await b.command("status")
            if await b.wait("status") != "1,0":
                raise RuntimeError("new worker did not retain the expected active invocation")
            await b.command("stop")
            await b.wait("stopped")
            for worker in children:
                if await worker.process.wait():
                    raise RuntimeError(f"participant {worker.role} failed")
            print(f"PASSED {mode}", flush=True)
        finally:
            gate.cut()
            if server is not None:
                server.close()
                await server.wait_closed()
            await asyncio.gather(*(w.stop() for w in children))


async def run(args):
    async with asyncio.timeout(60):
        await scenario(args, args.mode)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", required=True)
    parser.add_argument("--worker", type=lambda text: Path(text).resolve(strict=True), required=True)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--mode", required=True, choices=("graceful", "loss"))
    asyncio.run(run(parser.parse_args()))
