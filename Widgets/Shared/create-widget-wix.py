"""Build WiX source for a per-user widget installer from a fresh Windows publish."""

from pathlib import Path
import argparse
import hashlib
import json
import sys
import uuid
import xml.etree.ElementTree as ET

WIX = "http://wixtoolset.org/schemas/v4/wxs"

def identity(prefix, value):
    """Keep WiX identifiers stable across rebuilds of the same relative path."""
    return prefix + hashlib.sha256(value.encode()).hexdigest()[:24]


def child(parent, tag, **attrs):
    return ET.SubElement(parent, "{" + WIX + "}" + tag, attrs)


def new_package(name, version, namespace, minimum_build, requirement, description):
    """Create the per-user MSI header and shared installation directories."""
    ET.register_namespace("", WIX)
    root = ET.Element("{"+WIX+"}Wix")
    package = child(root, "Package", Name=name, Manufacturer="Umberto Giacobbi",
                    Version=version, Language="1033", UpgradeCode=str(namespace), Scope="perUser",
                    InstallerVersion="500", Compressed="yes")
    child(package, "MajorUpgrade", DowngradeErrorMessage=f"A newer version of {name} is installed.")
    child(package, "MediaTemplate", EmbedCab="yes", CompressionLevel="medium")
    # Windows Installer's legacy WindowsBuild value can report 9600 on modern Windows.
    # AppSearch reads the actual build from the native registry view before LaunchConditions.
    os_build = child(package, "Property", Id="WIDGET_OS_BUILD", Secure="yes")
    child(os_build, "RegistrySearch", Id="ReadActualWindowsBuild", Root="HKLM",
          Key="SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion", Name="CurrentBuildNumber",
          Type="raw", Bitness="always64")
    child(package, "Launch", Condition=f"Installed OR (VersionNT64 AND WIDGET_OS_BUILD >= {minimum_build})",
          Message=requirement)
    child(package, "Property", Id="ARPCOMMENTS", Value=description)
    child(package, "Property", Id="ARPNOMODIFY", Value="1")
    local = child(package, "StandardDirectory", Id="LocalAppDataFolder")
    programs = child(local, "Directory", Id="UserPrograms", Name="Programs")
    menu = child(package, "StandardDirectory", Id="ProgramMenuFolder")
    return root, package, programs, menu


def add_product(package, programs, menu, payload, *, name, namespace, executable, registry,
                app_id, icon, remove_user_startup, prefix=""):
    """Add one independent payload and shortcut, prefixing symbols for a shared MSI."""
    icon_id = prefix + "AppIcon"
    folder = prefix + "INSTALLFOLDER"
    child(package, "Icon", Id=icon_id, SourceFile=str(icon if icon is not None else payload / executable))
    install = child(programs, "Directory", Id=folder, Name=name)
    dirs = {".": install}
    files = sorted(p for p in payload.rglob("*") if p.is_file() and p.suffix.lower() != ".pdb")
    component_ids = []
    exe_file = None
    for file in files:
        relative = file.relative_to(payload).as_posix()
        parent = file.relative_to(payload).parent
        cumulative = Path()
        for part in parent.parts:
            ancestor = cumulative.as_posix()
            cumulative /= part
            key = cumulative.as_posix()
            if key not in dirs:
                dirs[key] = child(dirs[ancestor], "Directory", Id=prefix + identity("D", key), Name=part)
        key = identity("C", relative)
        comp_id = prefix + key
        comp = child(dirs[parent.as_posix()], "Component", Id=comp_id,
                     Guid=str(uuid.uuid5(namespace, relative)), Bitness="always64")
        file_id = prefix + identity("F", relative)
        child(comp, "File", Id=file_id, Source=str(file), Name=file.name, KeyPath="no")
        child(comp, "RegistryValue", Root="HKCU", Key=registry + r"\Components",
              Name=key, Type="integer", Value="1", KeyPath="yes")
        component_ids.append(comp_id)
        if relative == executable:
            exe_file = file_id
    if not exe_file:
        raise ValueError("Current Windows executable is missing")
    if remove_user_startup:
        action = prefix + "RemoveUserStartup"
        child(package, "CustomAction", Id=action, FileRef=exe_file,
              ExeCommand="--remove-windows-startup", Execute="deferred", Impersonate="yes", Return="ignore")
        sequence = package.find(f"{{{WIX}}}InstallExecuteSequence")
        if sequence is None:
            sequence = child(package, "InstallExecuteSequence")
        child(sequence, "Custom", Action=action, Before="RemoveFiles",
              Condition='REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE')
    for key, directory in dirs.items():
        registry_name = identity("R", key)
        comp_id = prefix + registry_name
        comp = child(directory, "Component", Id=comp_id, Guid=str(uuid.uuid5(namespace, "directory:"+key)), Bitness="always64")
        child(comp, "RemoveFolder", Id=prefix + identity("Remove", key), On="uninstall")
        child(comp, "RegistryValue", Root="HKCU", Key=registry + r"\Directories",
              Name=registry_name, Type="integer", Value="1", KeyPath="yes")
        component_ids.append(comp_id)
    shortcut_component = prefix + "MenuShortcut"
    comp = child(menu, "Component", Id=shortcut_component, Guid=str(uuid.uuid5(namespace, "menu-shortcut")), Bitness="always64")
    shortcut = child(comp, "Shortcut", Id=prefix + "StartMenuShortcut", Name=name, Target="[#"+exe_file+"]",
          WorkingDirectory=folder, Icon=icon_id, Advertise="no")
    child(shortcut,"ShortcutProperty",Key="System.AppUserModel.ID",Value=app_id)
    child(comp, "RegistryValue", Root="HKCU", Key=registry,
          Name="StartMenuShortcut", Type="integer", Value="1", KeyPath="yes")
    component_ids.append(shortcut_component)
    feature = child(package, "Feature", Id=prefix + "Application", Title=name, Level="1", AllowAbsent="no")
    for component_id in component_ids:
        child(feature, "ComponentRef", Id=component_id)
    return len(files)


def wix_source(payload, output, *, name, version, namespace, executable, registry, app_id,
               minimum_build, requirement, description, icon=None, remove_user_startup=True):
    """Author a single application package for the shared VibeKit MSI generator."""
    root, package, programs, menu = new_package(name, version, namespace, minimum_build, requirement, description)
    count = add_product(package, programs, menu, payload, name=name, namespace=namespace,
                        executable=executable, registry=registry, app_id=app_id, icon=icon,
                        remove_user_startup=remove_user_startup)
    child(package, "Property", Id="ARPPRODUCTICON", Value="AppIcon")
    ET.indent(root)
    ET.ElementTree(root).write(output, encoding="utf-8", xml_declaration=True)
    return count


def main():
    repository = Path(__file__).resolve().parents[2]
    sys.path.insert(0, str(repository / "scripts" / "packaging"))
    from vibeware_msi import add_installer_ui

    family = repository / "Widgets/Nostalgia"
    suite = json.loads((family / "build/suite.json").read_text(encoding="utf-8"))
    parser = argparse.ArgumentParser()
    parser.add_argument("widget", choices=["Nostalgia"])
    parser.add_argument("version")
    parser.add_argument("executable", choices=["Nostalgia.exe"])
    parser.add_argument("payload", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.output.exists():
        parser.error("WiX output already exists")
    if args.version != suite["windows_version"]:
        parser.error("The suite version must match suite.json")

    package_id = uuid.UUID(suite["windows_upgrade_code"])
    icon = family / "Launcher/Assets/Nostalgia.ico"
    root, package, programs, menu = new_package(
        "Nostalgia", args.version, package_id, 22000, "64-bit Windows 11 or newer is required.",
        "Five VibeWare desktop effects managed by Nostalgia.")
    payload = args.payload.resolve()
    count = add_product(package, programs, menu, payload, name="Nostalgia",
                        namespace=package_id, executable=args.executable, registry=r"Software\VibeWare\Nostalgia\Installer",
                        app_id="biz.umbertogiacobbi.Nostalgia", icon=icon, remove_user_startup=True)
    child(package, "Property", Id="ARPPRODUCTICON", Value="AppIcon")
    add_installer_ui(root, payload=payload, executable=args.executable, output=args.output,
                     home_url="https://github.com/umbertotechnopreneur/VibeKit/tree/main/Widgets/Nostalgia",
                     logo=icon, runtime_type="desktop", show_completion=True)
    ET.indent(root)
    ET.ElementTree(root).write(args.output, encoding="utf-8", xml_declaration=True)
    print(f"Files in installer: {count}")


if __name__ == "__main__":
    main()
