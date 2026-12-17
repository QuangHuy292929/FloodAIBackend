"""Exercise the multi-basin HTTP surface against Open-Meteo and an isolated outage."""

import argparse
import base64
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import socket
import subprocess
from threading import Thread
import time
from urllib.error import HTTPError, URLError
from urllib.parse import parse_qs, urlsplit
from urllib.request import urlopen


def save(path, data):
    path.write_text(json.dumps(data,indent=2,ensure_ascii=False)+"\n",encoding="utf-8")


def read(base, path, expected=200):
    try:
        with urlopen(base+path,timeout=30) as response:
            assert response.status == expected
            return json.load(response)
    except HTTPError as error:
        assert error.code == expected, (path,error.code,expected)
        return json.load(error)


@contextmanager
def app(dll, output, name, provider, environment="Development"):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1",0))
        port=sock.getsockname()[1]
    base=f"http://127.0.0.1:{port}"
    env={**os.environ,"ASPNETCORE_ENVIRONMENT":environment,"DOTNET_ENVIRONMENT":environment,
        "FlowForecast__BaseUrl":provider,"FlowForecast__PrefetchEnabled":"false",
        "FlowForecast__SnapshotRoot":str(output/(name+"-snapshots"))}
    with (output/(name+".log")).open("wb") as log:
        flags=subprocess.CREATE_NO_WINDOW if os.name=="nt" else 0
        process=subprocess.Popen(["dotnet",str(dll),"--urls",base],env=env,stdout=log,
                                 stderr=subprocess.STDOUT,creationflags=flags)
        try:
            for _ in range(80):
                if process.poll() is not None: raise RuntimeError(f"Backend exited. See {name}.log")
                try:
                    with urlopen(base+"/health",timeout=2) as health: assert health.status==200
                    break
                except URLError: time.sleep(.2)
            else: raise RuntimeError("Backend health timeout.")
            yield base
        finally:
            process.terminate()
            process.wait(timeout=10)


def live(dll, output):
    forecasts = {"nong_son":("vu_gia_thu_bon","glofas_v4:15.725:108.025"),
                 "thanh_my":("vu_gia_thu_bon","glofas_v4:15.725:107.775"),
                 "son_tay":("song_hong","glofas_v4:21.175:105.525"),
                 "cung_son":("song_ba","glofas_v4:13.025:108.975")}
    findings={}
    with app(dll,output,"live","https://flood-api.open-meteo.com/") as base:
        openapi=read(base,"/openapi/v1.json")
        routes=["/api/v1/river-basins","/api/v1/river-basins/{basinCode}",
                "/api/v1/river-basins/{basinCode}/flow-summary","/api/v1/forecast-locations",
                "/api/v1/areas/{areaCode}/hydrology","/api/v1/flow-forecasts/{stationCode}"]
        assert all("200" in openapi["paths"][route]["get"]["responses"] for route in routes)
        save(output/"openapi.json",openapi)
        assert len(read(base,"/api/v1/river-basins"))==5
        assert len(read(base,"/api/v1/river-basins/vu_gia_thu_bon")["locations"])==2
        read(base,"/api/v1/river-basins/unregistered",404)
        read(base,"/api/v1/flow-forecasts/unregistered",404)
        pending=read(base,"/api/v1/flow-forecasts/kim_long",422)
        assert pending["thresholdStatus"]=="THRESHOLD_UNAVAILABLE" and "predictions" not in pending
        assert read(base,"/api/v1/forecast-locations?areaCode=ha_noi&status=ACTIVE")[0]["code"]=="son_tay"
        hanoi=read(base,"/api/v1/areas/ha_noi/hydrology")
        assert hanoi["impactStatus"]=="NOT_EVALUATED" and hanoi["basins"][0]["basin"]["code"]=="song_hong"
        assert "flowSignal" not in json.dumps(hanoi) and "officialAlertLevel" not in json.dumps(hanoi)
        assert read(base,"/api/v1/areas/unmapped_area/hydrology")["mappingStatus"]=="UNMAPPED"
        save(output/"area-ha-noi.json",hanoi)
        for code,(basin,grid) in forecasts.items():
            data=read(base,"/api/v1/flow-forecasts/"+code)
            assert data["stationCode"]==code and data["basinCode"]==basin and data["grid"]["id"]==grid
            assert data["flowRiskReference"]["gridId"]==grid and data["flowRiskReference"]["sampleCount"]==5844
            assert data["flowRiskReference"]["forecastModelVersion"]==data["modelVersion"]=="glofas_v4"
            assert data["officialAlertLevel"] is None and not data["isOfficialFloodWarning"]
            assert len(data["predictions"])==len(data["dailyForecasts"])==8 and data["grid"]["verified"]
            assert data["summary"]["peakDischargeM3s"]==max(d["dischargeM3s"] for d in data["predictions"])
            files=list((output/"live-snapshots"/code).rglob("*.json"))
            assert len(files)==1
            snapshot=json.loads(files[0].read_text(encoding="utf-8"))
            assert snapshot["forecastLocationId"]==code and snapshot["providerGridIdentifier"]==grid
            assert snapshot["snapshotPath"]==files[0].relative_to(output/"live-snapshots").as_posix()
            raw=base64.b64decode(snapshot["providerResponseBase64"],validate=True)
            assert hashlib.sha256(raw).hexdigest()==snapshot["sourceBodySha256"]
            result=json.loads(raw)
            lat,lon=map(float,grid.split(":")[1:])
            assert abs(result["latitude"]-lat)<.002 and abs(result["longitude"]-lon)<.002
            findings[code]={"gridId":grid,"status":data["dataQuality"]["status"],"peak":data["summary"]["peakDischargeM3s"],
                            "peakDateUtc":data["summary"]["peakDateUtc"],"signal":data["summary"]["overallFlowSignal"],
                            "snapshot":files[0].relative_to(output).as_posix()}
            save(output/(code+".json"),data)
        basin=read(base,"/api/v1/river-basins/song_ba/flow-summary")
        assert len(basin["locations"])==2 and "dischargeM3s" not in basin
        by_code={item["locationCode"]:item for item in basin["locations"]}
        assert by_code["cung_son"]["summary"] and by_code["phu_lam"]["forecastStatus"]=="NOT_SUPPORTED"
        save(output/"basin-song-ba.json",basin)
    return findings


class IsolatedOutage(BaseHTTPRequestHandler):
    def do_GET(self):
        path=urlsplit(self.path)
        query=parse_qs(path.query)
        if path.path!="/v1/flood":
            self.send_error(404)
            return
        if query["longitude"]==["108.025"]:
            self.send_error(503)
            return
        initial=datetime.now(timezone.utc).date()
        response={"latitude":float(query["latitude"][0]),"longitude":float(query["longitude"][0]),
            "utc_offset_seconds":0,"daily_units":{"river_discharge":"m³/s"},
            "daily":{"time":[str(initial+timedelta(days=i)) for i in range(8)],"river_discharge":[100]*8}}
        body=json.dumps(response).encode()
        self.send_response(200)
        self.send_header("Content-Type","application/json")
        self.send_header("Content-Length",str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self,*args):
        pass


def outage(dll, output):
    with ThreadingHTTPServer(("127.0.0.1",0),IsolatedOutage) as server:
        thread=Thread(target=server.serve_forever,daemon=True)
        thread.start()
        try:
            provider=f"http://127.0.0.1:{server.server_port}/"
            with app(dll,output,"outage",provider) as base:
                data=read(base,"/api/v1/river-basins/vu_gia_thu_bon/flow-summary")
                items={row["locationCode"]:row for row in data["locations"]}
                assert items["nong_son"]["forecastStatus"]=="UNAVAILABLE"
                assert items["thanh_my"]["summary"]["peakDischargeM3s"]==100
                assert read(base,"/api/v1/flow-forecasts/nong_son",503)["status"]==503
                return {code:row["forecastStatus"] for code,row in items.items()}
        finally:
            server.shutdown()
            thread.join()


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dll",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    args=parser.parse_args()
    args.output=args.output.resolve()
    args.output.mkdir(parents=True,exist_ok=False)
    summary={"live":live(args.dll.resolve(),args.output),"isolatedOutage":outage(args.dll.resolve(),args.output)}
    save(args.output/"result.json",summary)
    print(json.dumps(summary,indent=2))
