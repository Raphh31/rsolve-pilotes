using System;
using System.Collections.Generic;
using System.Linq;
using RsolvePilotes.Infra;
using RsolvePilotes.Models;

namespace RsolvePilotes.Services
{
    /// <summary>Lit le matériel et le système via WMI.</summary>
    public static class SystemInfoService
    {
        static readonly int[] LaptopChassis = { 8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32 };

        public static SystemInfo Get()
        {
            var info = new SystemInfo { ComputerName = Environment.MachineName };

            Safe(() =>
            {
                var os = Wmi.Query("SELECT Caption, Version, BuildNumber, OSArchitecture FROM Win32_OperatingSystem").FirstOrDefault();
                if (os == null) return;
                info.OsName = Wmi.Str(os, "Caption").Replace("Microsoft ", "");
                info.OsVersion = Wmi.Str(os, "Version");
                info.OsBuild = Wmi.Str(os, "BuildNumber");
                info.OsArch = Wmi.Str(os, "OSArchitecture");
            });

            Safe(() =>
            {
                var cs = Wmi.Query("SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
                if (cs == null) return;
                info.PcManufacturer = Wmi.Str(cs, "Manufacturer");
                info.PcModel = Wmi.Str(cs, "Model");
                long.TryParse(Wmi.Str(cs, "TotalPhysicalMemory"), out info.RamBytes);
            });

            Safe(() =>
            {
                var cpu = Wmi.Query("SELECT Name, Manufacturer FROM Win32_Processor").FirstOrDefault();
                if (cpu == null) return;
                info.Cpu = Wmi.Str(cpu, "Name");
                info.CpuManufacturer = Wmi.Str(cpu, "Manufacturer");
            });

            Safe(() =>
            {
                foreach (var m in Wmi.Query("SELECT * FROM Win32_PhysicalMemory"))
                {
                    var stick = new RamStick
                    {
                        Manufacturer = Wmi.Str(m, "Manufacturer"),
                        PartNumber = Wmi.Str(m, "PartNumber"),
                    };
                    long.TryParse(Wmi.Str(m, "Capacity"), out stick.CapacityBytes);
                    // ConfiguredClockSpeed n'existe pas sur Windows 7
                    var speed = Wmi.Str(m, "ConfiguredClockSpeed");
                    if (string.IsNullOrEmpty(speed) || speed == "0") speed = Wmi.Str(m, "Speed");
                    stick.Speed = speed;
                    info.RamSticks.Add(stick);
                }
            });

            Safe(() =>
            {
                var b = Wmi.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault();
                if (b == null) return;
                info.BoardManufacturer = Wmi.Str(b, "Manufacturer");
                info.BoardProduct = Wmi.Str(b, "Product");
            });

            Safe(() =>
            {
                var bios = Wmi.Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
                if (bios == null) return;
                info.BiosVersion = Wmi.Str(bios, "SMBIOSBIOSVersion");
                info.BiosDate = Wmi.Date(Wmi.Str(bios, "ReleaseDate"));
            });

            Safe(() =>
            {
                foreach (var g in Wmi.Query("SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController"))
                {
                    info.Gpus.Add(new GpuInfo
                    {
                        Name = Wmi.Str(g, "Name"),
                        DriverVersion = Wmi.Str(g, "DriverVersion"),
                        DriverDate = Wmi.Date(Wmi.Str(g, "DriverDate")),
                        PnpDeviceId = Wmi.Str(g, "PNPDeviceID"),
                    });
                }
            });

            Safe(() =>
            {
                foreach (var d in Wmi.Query("SELECT Model, Size, InterfaceType, MediaType FROM Win32_DiskDrive"))
                {
                    var disk = new DiskInfo
                    {
                        Model = Wmi.Str(d, "Model"),
                        Interface = Wmi.Str(d, "InterfaceType"),
                        MediaType = Wmi.Str(d, "MediaType"),
                    };
                    long.TryParse(Wmi.Str(d, "Size"), out disk.SizeBytes);
                    info.Disks.Add(disk);
                }
            });

            Safe(() =>
            {
                foreach (var e in Wmi.Query("SELECT ChassisTypes FROM Win32_SystemEnclosure"))
                {
                    if (Wmi.Raw(e, "ChassisTypes") is ushort[] types && types.Any(t => LaptopChassis.Contains(t)))
                        info.IsLaptop = true;
                }
            });

            return info;
        }

        public static List<InfoSection> ToSections(SystemInfo s)
        {
            var list = new List<InfoSection>();

            list.Add(new InfoSection
            {
                Title = "Système",
                Rows =
                {
                    new InfoRow("Nom du PC", s.ComputerName),
                    new InfoRow("Windows", s.OsName),
                    new InfoRow("Version", s.OsVersion + (string.IsNullOrEmpty(s.OsBuild) ? "" : " (build " + s.OsBuild + ")")),
                    new InfoRow("Architecture", s.OsArch),
                    new InfoRow("Fabricant / modèle", (s.PcManufacturer + " " + s.PcModel).Trim()),
                    new InfoRow("Type", s.IsLaptop ? "Portable" : "Fixe"),
                }
            });

            var cpu = new InfoSection
            {
                Title = "Processeur et mémoire",
                Rows =
                {
                    new InfoRow("Processeur", s.Cpu),
                    new InfoRow("RAM totale", Format.Size(s.RamBytes)),
                }
            };
            int i = 1;
            foreach (var r in s.RamSticks)
            {
                var desc = Format.Size(r.CapacityBytes);
                if (!string.IsNullOrEmpty(r.Speed) && r.Speed != "0") desc += " · " + r.Speed + " MHz";
                var brand = (r.Manufacturer + " " + r.PartNumber).Trim();
                if (!string.IsNullOrEmpty(brand)) desc += " · " + brand;
                cpu.Rows.Add(new InfoRow("Barrette " + i++, desc));
            }
            list.Add(cpu);

            list.Add(new InfoSection
            {
                Title = "Carte mère",
                Rows =
                {
                    new InfoRow("Fabricant", s.BoardManufacturer),
                    new InfoRow("Modèle", s.BoardProduct),
                    new InfoRow("BIOS", s.BiosVersion + (s.BiosDate.HasValue ? " du " + Format.Date(s.BiosDate) : "")),
                }
            });

            var gpu = new InfoSection { Title = "Carte(s) graphique(s)" };
            foreach (var g in s.Gpus)
                gpu.Rows.Add(new InfoRow(g.Name, "Pilote " + g.DriverVersion + (g.DriverDate.HasValue ? " du " + Format.Date(g.DriverDate) : "")));
            list.Add(gpu);

            var disks = new InfoSection { Title = "Disques" };
            foreach (var d in s.Disks)
                disks.Rows.Add(new InfoRow(d.Model, Format.Size(d.SizeBytes) + (string.IsNullOrEmpty(d.Interface) ? "" : " · " + d.Interface)));
            list.Add(disks);

            return list;
        }

        static void Safe(Action a)
        {
            try { a(); } catch { /* une classe WMI manquante ne doit pas bloquer le reste */ }
        }
    }
}
