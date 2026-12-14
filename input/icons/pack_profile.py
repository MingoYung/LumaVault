"""Build the code-free Windows input-indicator resource DLL using LIEF 0.17."""
from pathlib import Path
import struct

import lief


def build(source, output):
    data = source.read_bytes()
    reserved, kind, count = struct.unpack_from("<HHH", data)
    if (reserved, kind) != (0, 1) or count == 0:
        raise ValueError("Invalid multi-size Windows icon")
    directory = lief.PE.ResourceDirectory()
    icons = directory.add_child(lief.PE.ResourceDirectory(3))  # RT_ICON
    groups = directory.add_child(lief.PE.ResourceDirectory(14))  # RT_GROUP_ICON
    group = bytearray(data[:6])
    for index in range(count):
        fields = struct.unpack_from("<BBBBHHII", data, 6 + 16 * index)
        length, offset = fields[-2:]
        image = data[offset:offset + length]
        if len(image) != length:
            raise ValueError("Truncated icon image")
        resource = icons.add_child(lief.PE.ResourceDirectory(index + 1))
        resource.add_child(lief.PE.ResourceData(list(image)))  # neutral language
        group.extend(struct.pack("<BBBBHHIH", *fields[:-1], index + 1))
    groups.add_child(lief.PE.ResourceDirectory(101)).add_child(lief.PE.ResourceData(list(group)))

    # Give the builder space for the resource tree without creating a .text section.
    section = lief.PE.Section(".rsrc")
    size = (len(data) + 4095) // 4096 * 4096 + 4096
    section.content = [0] * size
    section.size = size
    section.virtual_size = size
    section.characteristics = (
        lief.PE.Section.CHARACTERISTICS.MEM_READ | lief.PE.Section.CHARACTERISTICS.CNT_INITIALIZED_DATA
    )
    factory = lief.PE.Factory.create(lief.PE.PE_TYPE.PE32_PLUS)
    factory.add_section(section)
    binary = factory.get()
    resources = binary.data_directory(lief.PE.DataDirectory.TYPES.RESOURCE_TABLE)
    resources.rva = binary.get_section(".rsrc").virtual_address
    resources.size = size
    binary.header.add_characteristic(lief.PE.Header.CHARACTERISTICS.DLL)
    binary.header.add_characteristic(lief.PE.Header.CHARACTERISTICS.EXECUTABLE_IMAGE)
    binary.set_resources(directory)
    binary.write(str(output))
    packed = lief.PE.parse(str(output))
    if (not packed.resources_manager.has_icons or packed.optional_header.addressof_entrypoint != 0 or packed.has_imports or
            any(section.has_characteristic(lief.PE.Section.CHARACTERISTICS.MEM_EXECUTE)
                for section in packed.sections)):
        raise ValueError("Expected a resource-only DLL with no entry point")


if __name__ == "__main__":
    base = Path(__file__).resolve().parent
    build(base / "luma-profile.ico", base / "LumaInput.Icons.dll")
