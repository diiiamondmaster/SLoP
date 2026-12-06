using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SLoP.Core;

namespace SLoP.Views;

/// <summary>v6.4: the kick dialog - quick reasons + an optional free-text note.
/// The reason is the data the filter fixes are mined from, and "mis-click -
/// undo me" exists because the owner knows the current kicked set has false
/// positives in it.</summary>
public partial class KickDialog : Window
{
    private string _reason = "";

    public string Reason => _reason;

    public KickDialog()
    {
        InitializeComponent();
        BtnKick.Click += (_, _) =>
        {
            var note = (NoteBox.Text ?? "").Trim();
            _reason = string.IsNullOrEmpty(note) ? _reason : _reason + " | " + note;
            Close(true);
        };
        BtnCancel.Click += (_, _) => Close(false);
    }

    public void Load(ListingSnapshotRow snap, string category)
    {
        var t = snap.Title ?? "";
        TitleText.Text = t;
        PriceText.Text = $"{category} | {snap.Seller} | ${snap.Price:F2} + ${(snap.Ship < 0 ? 0 : snap.Ship):F2} = ${snap.Total:F2}" +
                          (snap.Flag.Length > 0 ? $" | flag: {Trunc(snap.Flag, 80)}" : "");
        ReasonPanel.Children.Clear();
        foreach (var quick in ListingKick.QuickReasons)
        {
            var key = quick.Split(" - ")[0];
            var label = quick.Split(" - ", 2).Length > 1 ? quick.Split(" - ")[1] : quick;
            var b = new Button
            {
                Content = label[..1].ToUpperInvariant() + label[1..],
                Classes = { "pill" },
                Margin = new Avalonia.Thickness(0, 0, 6, 4),
                Tag = key,
            };
            b.Click += (_, _) =>
            {
                _reason = (string)b.Tag!;
                foreach (var other in ReasonPanel.Children.OfType<Button>())
                    other.Classes.Remove("accent");
                b.Classes.Add("accent");
            };
            ReasonPanel.Children.Add(b);
        }
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";
}
