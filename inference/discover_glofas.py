"""Validate GloFAS v4 candidate reaches and build auditable threshold proposals."""

import argparse
from collections import deque
import hashlib
import json
from pathlib import Path
import re
import sys

START, END = "1997-01-01", "2012-12-31"


def candidates(entry, maps, np, moves):
    lat, lon, ldd, area = maps
    y, x = entry["latitude"], entry["longitude"]
    i, j = np.abs(lat-y).argmin(), np.abs(lon-x).argmin()

    def downstream(cell):
        step = moves.get(int(ldd[cell]))
        return (cell[0]+step[0], cell[1]+step[1]) if step else None

    def trace(outlet):
        seen = {outlet}
        queue = deque([outlet])
        while queue:
            a,b = queue.popleft()
            if a in (0,len(lat)-1) or b in (0,len(lon)-1):
                return None, len(seen)
            for dy,dx in moves.values():
                n = a+dy,b+dx
                if n not in seen and downstream(n)==(a,b):
                    seen.add(n)
                    queue.append(n)
        km2 = sum(6371.0088**2*np.deg2rad(.05)*
                  (np.sin(np.deg2rad(lat[a]+.025))-np.sin(np.deg2rad(lat[a]-.025))) for a,_ in seen)
        return float(km2),len(seen)

    rows = []
    for a in range(i-2,i+3):
        for b in range(j-2,j+3):
            q = area[a,b]
            if not np.isfinite(q) or q <= 0:
                continue
            d = 111.195*np.hypot(lat[a]-y,(lon[b]-x)*np.cos(np.deg2rad(y)))
            if d>8:
                continue
            cell = downstream((a,b))
            expected = entry.get("referenceAreaKm2")
            matched = expected is not None and abs(q/expected-1)<=.20
            next_area = area[cell] if cell is not None else np.nan
            traced, n = trace((a,b)) if matched and next_area>q else (None,None)
            rows.append({"latitude":round(float(lat[a]),3), "longitude":round(float(lon[b]),3),
                "distanceKm":float(d),"upstreamAreaKm2":float(q),
                "downstream":None if cell is None else [round(float(lat[cell[0]]),3),round(float(lon[cell[1]]),3)],
                "downstreamAreaKm2":float(next_area) if np.isfinite(next_area) else None,
                "traceAreaKm2":traced,"traceCellCount":n,
                "pass":bool(traced is not None and abs(traced/q-1)<=.02)})
    return sorted(rows,key=lambda r:r["distanceKm"])


def run(items, destination, cache, promote):
    import numpy as np
    import pandas as pd
    from netCDF4 import Dataset
    from sources import (FLOOD, MAPS, MAP_ROOT, MOVES, daily, fetch_maps,
                         grid_matches, http, request, sha, utc_now)
    destination.mkdir(parents=True, exist_ok=False)
    fetch_maps(cache)
    with Dataset(cache/"ldd.nc") as network, Dataset(cache/"uparea.nc") as upstream:
        lat,lon = np.asarray(network["lat"][:]),np.asarray(network["lon"][:])
        np.testing.assert_array_equal(lat,upstream["lat"][:])
        np.testing.assert_array_equal(lon,upstream["lon"][:])
        if not (np.allclose(np.diff(lat),-.05) and np.allclose(np.diff(lon),.05)):
            raise ValueError("Unexpected JRC grid resolution")
        yy,xx = np.flatnonzero((lat>0)&(lat<34)),np.flatnonzero((lon>84)&(lon<120))
        maps=(lat[yy],lon[xx],network["Band1"][yy,xx].filled(255),
              upstream["Band1"][yy,xx].filled(np.nan)/1e6)
    maps_evidence={name:{"url":MAP_ROOT+remote,"sha256":sha(cache/name)} for name,remote in MAPS.items()}
    records=[]
    with http() as session:
        for entry in items:
            out={"code":entry["code"],"status":"PENDING_VERIFICATION","coordinateSource":entry["coordinateSource"]}
            out.update({key: entry[key] for key in ("basinCode","riverBranchCode","referenceStationName")})
            records.append(out)
            try:
                grid_rows=candidates(entry,maps,np,MOVES)
                out["gridCandidates"]=grid_rows
                chosen=next((g for g in grid_rows if g["pass"]),None)
                probe=chosen or {"latitude":entry["latitude"],"longitude":entry["longitude"]}
                query=dict(latitude=probe["latitude"],longitude=probe["longitude"],cell_selection="nearest",
                           timezone="GMT",daily="river_discharge")
                live,receipt=request(session,FLOOD,**query,models="forecast_v4",forecast_days=8,past_days=0)
                last=daily(live,"river_discharge","m³/s")
                out["forecastRequest"]=receipt
                out["providerReturned"]=[live["latitude"],live["longitude"]]
                out["forecastCount"]=int(last.count())
                if len(last)!=8 or last.isna().any() or str(last.index[0].date())!=receipt["fetched_at"][:10]:
                    raise ValueError("Incomplete D0–D7 forecast")
                if chosen is None:
                    out["reason"]="No reach met independent area, downstream and network-trace checks."
                    continue
                if not grid_matches(live,chosen["latitude"],chosen["longitude"]):
                    raise ValueError("Forecast returned a different grid")
                hist,receipt=request(session,FLOOD,**query,models="consolidated_v4",start_date=START,end_date=END)
                out["historyRequest"]=receipt
                q=daily(hist,"river_discharge","m³/s")
                out["historyChecks"] = {"returned":[hist["latitude"],hist["longitude"]],
                    "first":str(q.index[0].date()),"last":str(q.index[-1].date()),"count":int(q.count()),
                    "nonzeroFraction":float(q.gt(0).mean()),"max":float(q.max()) if q.notna().any() else None}
                out["testedGrid"] = chosen
                if not grid_matches(hist,chosen["latitude"],chosen["longitude"]) or not q.index.equals(
                        pd.date_range(START,END)) or not q.notna().all() or q.gt(0).mean() < .95:
                    raise ValueError("History grid, coverage or minimum nonzero rate not verified")
                path=destination/f"{entry['code']}-historical.csv"
                q.rename("river_discharge_m3s").rename_axis("date_utc").to_csv(path,lineterminator="\n")
                grid_id=f"glofas_v4:{chosen['latitude']:.3f}:{chosen['longitude']:.3f}"
                p90,p95,p99=map(float,q.quantile([.90,.95,.99],interpolation="linear"))
                out.update({"status":"ACTIVE" if entry["code"] in promote else "PENDING_VERIFICATION",
                    "reason":"Eligible model reach; approved for forecast registry." if entry["code"] in promote
                             else "Eligible model reach; activation deferred by pilot scope.",
                    "grid":{"id":grid_id,"latitude":chosen["latitude"],"longitude":chosen["longitude"],
                            "upstreamAreaKm2":chosen["upstreamAreaKm2"]},
                    "reference":{"forecastModelVersion":"glofas_v4","historyProduct":"consolidated_v4",
                        "gridId":grid_id,"startDate":START,"endDate":END,"method":"EMPIRICAL_DAILY_QUANTILE_LINEAR",
                        "historySha256":hashlib.sha256(path.read_bytes()).hexdigest(),"p90M3s":p90,"p95M3s":p95,
                        "p99M3s":p99,"sampleCount":len(q),"verifiedAt":utc_now()}})
            except (ValueError,KeyError,IndexError,RuntimeError,OSError) as error:
                out["reason"]=str(error)
            print(entry["code"],out["status"],out.get("grid"),out.get("reason"),flush=True)
    (destination/"discovery.json").write_text(json.dumps({"maps":maps_evidence,"locations":records},
        ensure_ascii=False,indent=2,allow_nan=False)+"\n",encoding="utf-8")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidates",type=Path,required=True)
    parser.add_argument("--maps",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    parser.add_argument("--ml-root",type=Path,default=Path(__file__).resolve().parents[2]/"ml/vgtb_flow")
    parser.add_argument("--promote",action="append",default=[])
    args=parser.parse_args()
    items=json.loads(args.candidates.read_text(encoding="utf-8-sig"))
    if not isinstance(items,list) or not 1<=len(items)<=12 or any(not isinstance(x,dict) for x in items):
        parser.error("Candidates must be an array of 1–12 objects")
    for row in items:
        if any(not isinstance(row.get(k),str) or not row[k].strip()
               for k in ("code","basinCode","riverBranchCode","referenceStationName","coordinateSource")):
            parser.error("Code, basin, branch, reference station and coordinate source are required")
        if not isinstance(row.get("latitude"),(int,float)) or not isinstance(row.get("longitude"),(int,float)) \
                or not 1<row["latitude"]<33 or not 85<row["longitude"]<119:
            parser.error("Coordinates must be within the survey map")
        area=row.get("referenceAreaKm2")
        if area is not None and (not isinstance(area,(int,float)) or not 0<area<1e8):
            parser.error("Reference area must be a positive number or null")
    names={i["code"] for i in items}
    if len(names)!=len(items) or not 1<=len(items)<=12 or any(
            not re.fullmatch(r"[a-z0-9]+(?:_[a-z0-9]+)*",n) for n in names) or not set(args.promote)<=names:
        parser.error("Provide 1–12 unique safe candidate codes and known promotion codes")
    sys.path.insert(0,str(args.ml_root.resolve()))
    run(items,args.output,args.maps,set(args.promote))

