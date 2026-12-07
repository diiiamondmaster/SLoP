using System;
using SLoP.Core;
var t="GIGABYTE B550M GAMING X WIFI6 AM4 AMD B550 DDR4 Micro ATX Motherboard";
var p=MoboParser.Parse(t);
Console.WriteLine($"socket={p.Socket} amb={p.SocketAmbiguous} oem={p.OemOrLaptop} combo={p.ComboBundle} acc={p.AccessoryProduct} shield={p.ShieldMissing} ff={p.FormFactor}");
Console.WriteLine("cap="+PartsCatalog.Find("mobo-am4")?.CapacityLabel);
