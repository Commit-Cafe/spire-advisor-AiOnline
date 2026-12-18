"""构建并打发布包。

用法：
    python build_release.py                          # 构建（dotnet 需在 PATH 里）并打包
    python build_release.py --sts2-dir "D:\\Games\\Slay the Spire 2"
    python build_release.py --skip-build             # 已构建好，只打包

产物：dist/SpireAdvisorAiOnline-v<版本>.zip，解压到游戏目录后得到
<游戏目录>\\mods\\SpireAdvisorAiOnline\\{SpireAdvisorAiOnline.dll, mod_manifest.json, SpireAdvisorAiOnline.json}
"""
import argparse
import json
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
MANIFEST = ROOT / "mod_manifest.json"
CONFIG = ROOT / "SpireAdvisorAiOnline.json"
BUILT = ROOT / "src" / "bin" / "Release" / "net9.0" / "SpireAdvisorAiOnline.dll"
DIST = ROOT / "dist"
MOD_ID = "SpireAdvisorAiOnline"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--sts2-dir", help="游戏目录（里面有 SlayTheSpire2.exe）；默认按 Steam 安装位置")
    parser.add_argument("--skip-build", action="store_true", help="跳过构建，只打包")
    args = parser.parse_args()

    manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
    version = manifest["version"]
    if manifest.get("id") != MOD_ID:
        print(f"mod_manifest.json 的 id 不是 {MOD_ID}：{manifest.get('id')}")
        return 1

    if not args.skip_build:
        command = ["dotnet", "build", "-c", "Release"]
        if args.sts2_dir:
            command.append(f"-p:Sts2Dir={args.sts2_dir}")
        print("运行：" + " ".join(command))
        result = subprocess.run(command, cwd=ROOT / "src")
        if result.returncode != 0:
            print("构建失败。")
            return result.returncode

    if not BUILT.exists():
        print(f"没有找到构建产物：{BUILT}")
        return 1
    newest_source = max((ROOT / "src").glob("*.cs"), key=lambda p: p.stat().st_mtime)
    if newest_source.stat().st_mtime > BUILT.stat().st_mtime:
        print(f"构建产物比源码旧（最新源文件：{newest_source.name}），请去掉 --skip-build 重新构建。")
        return 1

    DIST.mkdir(exist_ok=True)
    target = DIST / f"{MOD_ID}-v{version}.zip"
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
        for source in (BUILT, MANIFEST, CONFIG):
            archive.write(source, f"mods/{MOD_ID}/{source.name}")
    print(f"已生成 {target}")
    with zipfile.ZipFile(target) as archive:
        for name in archive.namelist():
            print("  " + name)
    return 0


if __name__ == "__main__":
    sys.exit(main())
