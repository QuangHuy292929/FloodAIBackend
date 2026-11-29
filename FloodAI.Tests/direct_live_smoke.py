"""Run the local ASP.NET host against the real Open-Meteo Flood API."""

import argparse
import base64
from datetime import date, datetime, timedelta
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import time
from urllib.error import HTTPError, URLError
from urllib.parse import parse_qs, urlsplit
from urllib.request import urlopen


def get(url):
    with urlopen(url, timeout=30) as response:
        return response.status, json.load(response)


def run(dll, output, seed):
    output.mkdir(parents=True, exist_ok=False)
    if seed:
        shutil.copytree(seed,output/"snapshots")
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    base = f"http://127.0.0.1:{port}"
    env = {**os.environ, "ASPNETCORE_ENVIRONMENT":"Development",
           "DOTNET_ENVIRONMENT":"Development", "FlowForecast__SnapshotRoot":str(output/"snapshots"),
           "FlowForecast__BaseUrl":"https://flood-api.open-meteo.com/"}
    findings = []
    with (output/"backend.log").open("wb") as log:
        flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
        process = subprocess.Popen(["dotnet",str(dll),"--urls",base],env=env,stdout=log,
                                   stderr=subprocess.STDOUT,creationflags=flags)
        try:
            for _ in range(80):
                if process.poll() is not None:
                    raise RuntimeError("Backend terminated. See backend.log.")
                try:
                    with urlopen(f"{base}/health", timeout=2) as health:
                        assert health.status == 200
                    break
                except URLError:
                    time.sleep(.2)
            else:
                raise RuntimeError("Backend health check did not respond.")
            route = "/api/v1/flow-forecasts"
            _, openapi = get(f"{base}/openapi/v1.json")
            assert route + "/{stationCode}" in openapi["paths"]
            (output/"openapi.json").write_text(json.dumps(openapi,indent=2,ensure_ascii=False)+"\n",encoding="utf-8")
            try:
                get(f"{base}{route}/missing")
                raise AssertionError("Unregistered station should fail.")
            except HTTPError as exc:
                assert exc.code == 404
                assert json.load(exc)["status"] == 404
            for station, longitude in (("nong_son",108.025),("thanh_my",107.775)):
                count = len(list((output/"snapshots"/station).rglob("*.json")))
                status, forecast = get(f"{base}{route}/{station}")
                assert status == 200
                assert forecast["forecastMode"] == "DIRECT"
                assert forecast["source"] == "OPEN_METEO_GLOFAS"
                assert forecast["modelVersion"] == "glofas_v4"
                assert forecast["sourceProduct"] == "forecast_v4"
                assert forecast["dischargeUnit"] == "m3/s"
                assert forecast["grid"]["longitude"] == longitude
                assert forecast["issuedAt"] is None and forecast["officialAlertLevel"] is None
                assert forecast["waterLevelM"] is None
                fetched = datetime.fromisoformat(forecast["fetchedAt"])
                rows = forecast["predictions"]
                assert len(rows) == 8
                daily = forecast["dailyForecasts"]
                summary = forecast["summary"]
                assert len(daily) == 8 and forecast["grid"]["verified"]
                assert all(entry["dischargeM3s"] == legacy["dischargeM3s"] and
                           entry["targetDateUtc"] == legacy["targetDateUtc"]
                           and entry["flowSignal"] == (legacy["flowSignal"] if legacy["flowSignal"] != "BELOW_P90" else "NORMAL_FLOW")
                           and entry["isOfficialWarning"] is False for entry,legacy in zip(daily,rows,strict=True))
                assert summary["peakDischargeM3s"] == max(day["dischargeM3s"] for day in rows)
                assert forecast["dataQuality"]["gridVerificationStatus"] == "VERIFIED"
                assert forecast["isOfficialFloodWarning"] is False
                assert forecast["flowRiskReference"]["baselinePeriodScope"] == "ALL_YEAR"
                assert all(d["ensemble"]["interquartileWidthM3s"] == d["ensemble"]["p75M3s"] - d["ensemble"]["p25M3s"]
                           for d in daily if d["ensemble"] and d["ensemble"]["interquartileWidthM3s"] is not None)
                (output/f"{station}.json").write_text(json.dumps(forecast,indent=2,ensure_ascii=False)+"\n",encoding="utf-8")
                assert all(date.fromisoformat(row["targetDateUtc"]) == fetched.date()+timedelta(days=i)
                           and row["daysFromRetrievalDateUtc"] == i and row["dischargeM3s"] >= 0
                           for i,row in enumerate(rows))
                file = output/"snapshots"/station/str(fetched.date())/(forecast["snapshotId"]+".json")
                snapshot = json.loads(file.read_text(encoding="utf-8"))
                assert snapshot["forecast"] == forecast
                raw = base64.b64decode(snapshot["providerResponseBase64"],validate=True)
                assert sha256(raw).hexdigest() == snapshot["sourceBodySha256"]
                provider = json.loads(raw)
                assert abs(provider["latitude"]-15.725)<.002 and abs(provider["longitude"]-longitude)<.002
                query = parse_qs(urlsplit(snapshot["providerRequest"]).query)
                assert query["models"] == ["forecast_v4"]
                assert provider["daily"]["river_discharge"] == [r["dischargeM3s"] for r in rows]
                _, cached = get(f"{base}{route}/{station}")
                assert cached["snapshotId"] == forecast["snapshotId"]
                assert len(list((output/"snapshots"/station).rglob("*.json"))) == count + 1
                findings.append({"station":station,"httpStatus":status,"fetchedAt":forecast["fetchedAt"],
                    "providerUpdate":forecast["providerUpdate"],"providerGrid":[provider["latitude"],provider["longitude"]],
                    "firstTarget":rows[0]["targetDateUtc"],"lastTarget":rows[-1]["targetDateUtc"],
                    "d1":daily[1],"summary":summary,"dataQuality":forecast["dataQuality"],"snapshot":file.relative_to(output).as_posix()})
        finally:
            process.terminate()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
    result = {"openApiRoute":route+"/{stationCode}","unknownStationHttpStatus":404,"stations":findings}
    (output/"result.json").write_text(json.dumps(result,indent=2)+"\n",encoding="utf-8")
    print(json.dumps(result,indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dll", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--seed-snapshots",type=Path)
    args = parser.parse_args()
    run(args.dll.resolve(), args.output.resolve(), args.seed_snapshots)


