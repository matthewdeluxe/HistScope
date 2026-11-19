"""Builds fake browser profiles for testing HistScope.
Usage: python tests/make_fixture.py <users-folder> [seconds-to-hold-firefox-open]
"""
import sqlite3, json, sys, datetime as dt, configparser
from pathlib import Path

root = Path(sys.argv[1]); UTC = dt.timezone.utc
WK = dt.datetime(1601,1,1,tzinfo=UTC); UX = dt.datetime(1970,1,1,tzinfo=UTC); US = dt.timedelta(microseconds=1)
def t(s): return dt.datetime.strptime(s, "%Y-%m-%d %H:%M").astimezone(UTC)

def chromium(dirp, rows, dls=(), localstate=None):
    dirp.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(dirp / "History")
    con.executescript("""CREATE TABLE urls(id INTEGER PRIMARY KEY,url TEXT,title TEXT,visit_count INT,typed_count INT,last_visit_time INT,hidden INT);
    CREATE TABLE visits(id INTEGER PRIMARY KEY,url INT,visit_time INT,from_visit INT,transition INT,segment_id INT,visit_duration INT,originator_cache_guid TEXT);
    CREATE TABLE visit_source(id INTEGER PRIMARY KEY,source INT);
    CREATE TABLE downloads(id INTEGER PRIMARY KEY,guid TEXT,current_path TEXT,target_path TEXT,start_time INT,received_bytes INT,total_bytes INT,state INT,danger_type INT,interrupt_reason INT,end_time INT,opened INT,referrer TEXT,tab_url TEXT,mime_type TEXT);
    CREATE TABLE downloads_url_chains(id INT,chain_index INT,url TEXT);""")
    for i,(url,title,when,tr,dur,src,guid) in enumerate(rows,1):
        con.execute("INSERT INTO urls VALUES(?,?,?,?,?,0,0)",(i,url,title,1,1 if tr&0xff==1 else 0))
        con.execute("INSERT INTO visits VALUES(?,?,?,0,?,0,?,?)",(i,i,(t(when)-WK)//US,tr,dur*1000000,guid))
        if src is not None: con.execute("INSERT INTO visit_source VALUES(?,?)",(i,src))
    for i,(path,url,when,size) in enumerate(dls,1):
        con.execute("INSERT INTO downloads VALUES(?,?,?,?,?,?,?,1,0,0,0,0,?,?,?)",(i,"g",path,path,(t(when)-WK)//US,size,size,"https://ref.example/","https://files.example/page","application/pdf"))
        con.execute("INSERT INTO downloads_url_chains VALUES(?,0,?)",(i,url))
    con.commit(); con.close()
    if localstate: (dirp.parent/"Local State").write_text(json.dumps(localstate))

u = root/"jdoe"
chromium(u/r"AppData/Local/Google/Chrome/User Data/Default", [
    ("https://www.example-news.com/story","Morning news","2026-10-05 08:15",1,120,None,""),
    ("https://jobs.example-careers.com/search?q=analyst","Job search - analyst","2026-10-05 12:02",0,300,None,""),
    ("https://ads.tracker.example/redirect","","2026-10-05 12:02",0x80000000|0,0,None,""),
    ("https://www.example-shop.com/cart","Cart","2026-10-06 21:40",1,60,0,"phone-guid"),
    ("https://www.myhealth-portal.example/results","Lab results","2026-10-06 10:00",1,30,None,""),
    ("https://outofscope.example/","Old","2026-09-01 09:00",1,10,None,""),
], dls=[(r"C:\Users\jdoe\Downloads\resume_final.pdf","https://files.example/resume_final.pdf","2026-10-05 12:10",48213)],
   localstate={"profile":{"info_cache":{"Default":{"name":"Work","user_name":"jdoe@corp.example"}}}})
chromium(u/r"AppData/Local/Microsoft/Edge/User Data/Profile 1", [
    ("https://portal.corp.example/","Intranet <home> & \"tools\"","2026-10-07 09:01",2,500,None,""),
    ("https://ad.example/frame","","2026-10-07 09:01",3,0,None,""),
])
ff = u/r"AppData/Roaming/Mozilla/Firefox"; prof = ff/"Profiles"/"abcd1234.default-release"; prof.mkdir(parents=True)
(ff/"profiles.ini").write_text("[Profile0]\nName=default-release\nIsRelative=1\nPath=Profiles/abcd1234.default-release\n")
con = sqlite3.connect(prof/"places.sqlite"); con.execute("PRAGMA journal_mode=WAL"); con.execute("PRAGMA wal_autocheckpoint=0")
con.executescript("""CREATE TABLE moz_places(id INTEGER PRIMARY KEY,url TEXT,title TEXT,visit_count INT,typed INT);
CREATE TABLE moz_historyvisits(id INTEGER PRIMARY KEY,from_visit INT,place_id INT,visit_date INT,visit_type INT,session INT);
CREATE TABLE moz_anno_attributes(id INTEGER PRIMARY KEY,name TEXT);
CREATE TABLE moz_annos(id INTEGER PRIMARY KEY,place_id INT,anno_attribute_id INT,content TEXT,flags INT,expiration INT,type INT,dateAdded INT,lastModified INT);""")
for i,(url,title,when,vt) in enumerate([("https://www.example-forum.com/thread/42","Forum thread","2026-10-08 13:30",2),
        ("https://www.example-forum.com/thread/43","Next thread","2026-10-08 13:31",1),("https://redir.example/x","","2026-10-08 13:31",6)],1):
    con.execute("INSERT INTO moz_places VALUES(?,?,?,1,?)",(i,url,title,1 if vt==2 else 0))
    con.execute("INSERT INTO moz_historyvisits VALUES(?,0,?,?,?,0)",(i,i,(t(when)-UX)//US,vt))
con.execute("INSERT INTO moz_anno_attributes VALUES(1,'downloads/destinationFileURI')")
con.execute("INSERT INTO moz_annos VALUES(1,1,1,'file:///C:/Users/jdoe/Downloads/notes%20v2.txt',0,0,3,?,0)",((t("2026-10-08 13:35")-UX)//US,))
con.commit()
import os, time
# leave connection open so data stays in WAL; signal ready and sleep
print("ready", flush=True); time.sleep(float(sys.argv[2]) if len(sys.argv)>2 else 0)
con.close()
