# SPDX-License-Identifier: MPL-2.0
"""Build the five-project CPU subset, then run the exact upstream sample outside it."""
import hashlib, json, os, shutil, subprocess, sys, zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PROJECTS = ["Yukiori."+n for n in ("Core","Physics","Animation","Formats","Application")]
SHARP = "fe0895aa2930a2b1b65caa9f37db8bca35125ebdf9cc1b99d855f6afc5ff5946"
def sha(b):
    return hashlib.sha256(b).hexdigest()

def check(ok, why):
    if not ok:
        raise RuntimeError(why)

def inventory(base):
    return {f.relative_to(base).as_posix():sha(f.read_bytes()) for f in sorted(base.rglob("*")) if f.is_file() and f.relative_to(base).parts[0] != ".git"}

def environment(root):
    env={k:v for k,v in os.environ.items() if not k.upper().startswith(
        ("NUGET","RESTORE","MSBUILD","MDA_","MMD_","MODERN","DOTNET_","GIT_","CUSTOMAFTER","CUSTOMBEFORE"))}
    for key in ("TEMP","TMP","USERPROFILE","APPDATA","LOCALAPPDATA","DOTNET_CLI_HOME","NUGET_PACKAGES","MMD_DXC_CACHE","NUGET_HTTP_CACHE_PATH","NUGET_PLUGINS_CACHE_PATH","ModernCacheRoot"):
        folder=root/("packages" if key=="NUGET_PACKAGES" else key)
        folder.mkdir(parents=True)
        env[key]=str(folder)
    env.update(HOME=env["USERPROFILE"],DOTNET_CLI_TELEMETRY_OPTOUT="1",DOTNET_NOLOGO="1",
               DOTNET_GENERATE_ASPNET_CERTIFICATE="false",DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               MSBUILDDISABLENODEREUSE="1",DOTNET_ROOT=str(Path(shutil.which("dotnet")).parent))
    return env

def run(cwd,env,*args):
    print("dotnet", *args, flush=True)
    subprocess.run(["dotnet",*args],cwd=cwd,env=env,check=True)

def pack_import(folder,notices,record):
    folder.mkdir()
    (folder/"imports.targets").write_text('<Project><Import Project="$(MSBuildThisFileDirectory)$(MSBuildProjectName).props" /></Project>', encoding="utf-8")
    for name in PROJECTS:
        entries=ET.Element("Project")
        props=ET.SubElement(entries,"PropertyGroup")
        ET.SubElement(props,"PackageLicenseFile").text="LICENSE"
        ET.SubElement(props,"RepositoryCommit").text=record["source"]
        ET.SubElement(props,"RepositoryUrl").text=record["url"]
        ET.SubElement(props,"RepositoryType").text="git"
        items=ET.SubElement(entries,"ItemGroup")
        target=ET.Element("Project")
        copies=ET.SubElement(target,"ItemGroup")
        for path,h in notices.items():
            package=path if "/" not in path else "notices/"+path
            ET.SubElement(items,"Content",Include=str(ROOT/path),Pack="true",
                          PackagePath=package.rpartition("/")[0]+"/")
            ET.SubElement(copies,"_YukioriNotice",Include="$(MSBuildThisFileDirectory)../"+package,
                          TargetPath="Licenses/Yukiori/"+path,Sha256=h)
        ET.SubElement(target,"Import",Project="$(MSBuildThisFileDirectory)Yukiori.Notices.xml",
                      Condition="'$(_YukioriNoticesImported)' != 'true'")
        generated=folder/(name+".targets")
        ET.ElementTree(target).write(generated,encoding="utf-8")
        for f in (generated,ROOT/"scripts/sdk/Yukiori.Notices.xml"):
            ET.SubElement(items,"Content",Include=str(f),Pack="true",PackagePath="buildTransitive/")
        ET.ElementTree(entries).write(folder/(name+".props"),encoding="utf-8")

def main(out, dep, record):
    before=inventory(ROOT)
    check(before==dict(record["files"],**{"SOURCE.json":before["SOURCE.json"]}),"projection differs")
    check(not out.is_relative_to(ROOT) and not out.exists(),"use a fresh external directory")
    check(sha(dep.read_bytes())==SHARP,"expected original SharpZipLib 1.4.2 package")
    out.mkdir(parents=True)
    feed=out/"feed"
    feed.mkdir()
    shutil.copyfile(dep,feed/"sharpziplib.1.4.2.nupkg")
    config=out/"offline.config"
    config.write_text("<configuration><packageSources><clear/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>",encoding="utf-8")
    def build(cwd,env,proj):
        options=["--disable-build-servers","-m:1","-p:NuGetAudit=false","-p:UseSharedCompilation=false",
                 "-p:EnableSourceControlManagerQueries=false","-p:EnableSourceLink=false",
                 "-p:SourceRevisionId="+record["source"],"-p:RepositoryCommit="+record["source"],
                 "-p:PathMap="+str(cwd)+"=/_/src%2C"+env["ModernCacheRoot"]+"=/_/build","-p:ImportDirectoryBuildTargets=false","-p:ImportDirectoryPackagesProps=false"]
        if cwd!=ROOT:
            options+=["-p:ImportDirectoryBuildProps=false"]
        run(cwd,env,"--version")
        run(cwd,env,"restore",proj,"--configfile",str(config),"--source",str(feed),"--disable-parallel",
            *(["--locked-mode"] if cwd==ROOT else []),*options)
        run(cwd,env,"build",proj,"-c","Release","--no-restore",*options)
        return options
    producer=environment(out/"producer")
    options=build(ROOT,producer,"src/Yukiori.Application/Yukiori.Application.csproj")
    notices={path:before[path] for path in record["notices"]}
    imports=out/"pack"
    pack_import(imports,notices,record)
    expected={}
    for name in PROJECTS:
        proj=f"src/{name}/{name}.csproj"
        run(ROOT,producer,"pack",proj,"--no-build","--no-restore","-c","Release","-o",str(feed),
            "-p:CustomAfterMicrosoftCommonTargets="+str(imports/"imports.targets"),*options)
        with zipfile.ZipFile(feed/(name+".1.0.0.nupkg")) as z:
            for part in z.namelist():
                data=z.read(part).lower()
                for folder in (ROOT,out):
                    for sep in (str(folder),folder.as_posix()):
                        for enc in ("utf-8","utf-16le"):
                            check(sep.lower().encode(enc) not in data,"local path in "+part)
            dll=name+".dll"
            expected[dll]=sha(z.read("lib/net10.0/"+dll))
            check(expected[dll]==sha((Path(producer["ModernCacheRoot"])/"bin"/name/"Release/net10.0"/dll).read_bytes()),"producer DLL")
            for p,h in notices.items():
                check(sha(z.read(("notices/" if "/" in p else "")+p))==h,"notice "+p)
            nuspec=ET.fromstring(z.read(name+".nuspec"))
            check(nuspec.find(".//{*}repository").get("commit")==record["source"],"repository")
            check({d.get("id") for d in nuspec.findall(".//{*}dependency")}==set(record["dependencies"][name]),"graph "+name)
    with zipfile.ZipFile(feed/"sharpziplib.1.4.2.nupkg") as z:
        expected["ICSharpCode.SharpZipLib.dll"]=sha(z.read("lib/net6.0/ICSharpCode.SharpZipLib.dll"))
    work=out/"outside"
    work.mkdir()
    for path in (ROOT/"scripts/sdk/sample").glob("*.cs"):
        shutil.copyfile(path,work/path.name)
    for path in ("scripts/sdk/Host.cs","global.json","sample.csproj"):
        shutil.copyfile(ROOT/path,work/Path(path).name)
    client=environment(out/"consumer")
    check(not list(Path(client["NUGET_PACKAGES"]).iterdir()),"warm cache")
    build(work,client,"sample.csproj")
    obj=json.loads((work/"obj/project.assets.json").read_bytes())
    check(list(map(Path,obj["packageFolders"]))==[Path(client["NUGET_PACKAGES"])],"package cache")
    libs=obj["libraries"]
    check(set(libs)=={p+"/1.0.0" for p in PROJECTS}|{"SharpZipLib/1.4.2"} and
          all(v["type"]=="package" for v in libs.values()),"consumer graph")
    app=work/"bin/Release/net10.0"
    files=inventory(app)
    for dll,h in expected.items():
        check(files[dll]==h,dll)
    check({k for k in files if k.endswith(".dll")}==set(expected)|{"sample.dll"},"DLL inventory")
    for p,h in notices.items():
        check(files["Licenses/Yukiori/"+p]==h,p)
    (app/"payload.json").write_text(json.dumps(files),encoding="utf-8")
    runtime=out/"runtime"
    isolated=environment(runtime)
    def sample():
        return subprocess.run(["dotnet",str(app/"sample.dll"),str(runtime)],cwd=runtime,
                              env=isolated,capture_output=True,text=True,encoding="utf-8")
    result=sample()
    print(result.stdout,result.stderr,flush=True)
    cases=[s.split()[1] for s in result.stdout.splitlines() if s.startswith("PASS ")]
    check(result.returncode==0 and cases==[f"P{x:02}" for x in range(1,10)]+
          [f"H{x:02}" for x in range(1,7)]+["C01","C02"],"CPU example")
    loads={s.split()[1]:s.split()[-1] for s in result.stdout.splitlines() if s.startswith("LOAD ")}
    check(all(loads.get(p+".dll")==expected[p+".dll"] for p in PROJECTS),"loaded assemblies")
    victim=app/"Licenses/Yukiori/LICENSE"
    data=victim.read_bytes()
    try:
        victim.write_bytes(data+b"!")
        bad=sample()
        print("CONTROL",bad.returncode,bad.stderr)
        check(bad.returncode==20 and "REJECT hash Licenses/Yukiori/LICENSE" in bad.stderr
              and "START" not in bad.stdout,"notice negative")
    finally:
        victim.write_bytes(data)
    check(before==inventory(ROOT),"source mutation")
    (out/"result.json").write_text(json.dumps(dict(source=record["source"],manifest=before["SOURCE.json"],packages=inventory(feed),
         dlls=expected,loaded=loads,cases=cases,notices=len(notices),control=bad.returncode),indent=2),encoding="utf-8")

if __name__=="__main__":
    record=json.loads((ROOT/"SOURCE.json").read_bytes())
    main(Path(sys.argv[1]).resolve(),Path(sys.argv[2]).resolve(),record)
