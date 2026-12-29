using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    internal Form CatalogDialog(string initial = "")=>CreateCatalog(this,style,initial,this);

    internal static Form CreateCatalog(Form owner,ViewStyle style,string initial,MainForm? admin=null)
    {
        var dialog=Inspection(owner,style,$"PGN catalog · {PgnCatalog.Version}","catalog",out var grid,out var note,out var actions);
        Columns(owner,grid,("PGN",79),("Description",-157),("Source",111),("Transport",103),("Bytes",70),("Definition",126));
        var search=ViewUi.Entry("catalogSearch","PGN, field, manufacturer or VREG",owner.Px(286));
        search.Text=initial;
        var filter=ViewUi.Choice("Definition filter",owner.Px(142),"All entries","Complete","Partial","Experimental","Custom","Unverified","Raw layout","Range","Register");
        var source=ViewUi.Choice("Catalog source",owner.Px(128),"All sources","CANboat","Community","Reference","Custom","Victron");
        var tools=ViewUi.Tools("catalogFilters");
        tools.Controls.AddRange([search,source,filter,ViewUi.Button("clearCatalogFilter","Reset",()=>{
            search.Clear();
            filter.SelectedIndex=0;
            source.SelectedIndex=0;
            search.Focus();
        })]);
        var details=new TextBox
        {
            Name="catalogDetails",AccessibleName="Definition details",Multiline=true,ReadOnly=true,
            Dock=DockStyle.Bottom,Height=owner.Font.Height*6,ScrollBars=ScrollBars.Vertical,
            BackColor=style.Surface,ForeColor=style.Ink,BorderStyle=BorderStyle.FixedSingle
        };
        dialog.Controls.AddRange([tools,details]);
        dialog.Controls.SetChildIndex(tools,1);
        dialog.Controls.SetChildIndex(details,1);
        actions.Controls.Add(ViewUi.Button("catalogLicense","CANboat license…",()=>{
            using var license=new Form {
                Text="CANboat · Attribution and Apache 2.0 license",Font=owner.Font,StartPosition=FormStartPosition.CenterParent,
                ClientSize=dialog.ClientSize,MinimumSize=new Size(400,300)
            };
            license.Controls.Add(new TextBox {
                Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                BackColor=style.Surface,ForeColor=style.Ink,Text=Canboat.Notice.ReplaceLineEndings()
            });
            license.ShowDialog(dialog);
        }));
        if(admin!=null)actions.Controls.Add(ViewUi.Button("manageDatabase","Custom database…",()=>{
            using var manager=admin.DatabaseDialog();
            if (manager.ShowDialog(dialog)!=DialogResult.OK) return;
            search.Clear();
            filter.SelectedIndex=0;
            source.SelectedIndex=Canboat.Custom==null ? 0 : 4;
            dialog.Text=$"PGN catalog · {PgnCatalog.Version}";
            admin.catalog.ToolTipText=$"Browse {Canboat.PgnCount} PGNs from {PgnCatalog.Version}";
            RefreshResults();
        }));
        ViewUi.StyleTools(actions,style);
        ViewUi.StyleTools(tools,style);
        CatalogEntry[] rows=[];
        grid.CellValueNeeded+=(_,e)=>{
            if ((uint)e.RowIndex>=(uint)rows.Length) return;
            var row=rows[e.RowIndex];
            e.Value=e.ColumnIndex switch
            {
                0=>row.Pgn,1=>row.Description,2=>row.Source,3=>row.Transport,4=>row.Size,_=>row.Status
            };
        };
        void InspectRow()
        {
            if (grid.CurrentCell is not {} cell || (uint)cell.RowIndex>=(uint)rows.Length)
            {
                details.Text="No matching definitions. Change the search or reset the filters.";
                return;
            }
            var row=rows[cell.RowIndex];
            string support=row.Status=="Range" ? "Range fallback · raw inspection only" :
                row.Status=="Raw layout" ? $"Raw layout · {row.Id}" :
                row.Source=="Community" ? $"Experimental · Community variant · {row.Id}" :
                row.Source=="Reference" ? $"Unverified · {row.Id}" :
                $"{row.Source} · {row.Id}";
            details.Text=string.Join("\r\n",new[]{support,row.Discriminators,row.Fields,row.Notes.Trim()}
                .Where(x=>x.Length>0)).ReplaceLineEndings();
        }
        void RefreshResults()
        {
            string term=search.Text.Trim();
            grid.RowCount=0;
            // The register index is separate from the PGN count. Include its rows in
            // field and register searches, or browse the entire list by source.
            bool registers=source.Text=="Victron" || filter.Text=="Register" ||
                (source.SelectedIndex==0 && term.Length>0 && (term.Length==4 || !int.TryParse(term,out _)));
            var entries=source.Text=="Victron" ? VictronRegisters.Entries :
                registers ? Canboat.Entries.Concat(VictronRegisters.Entries) : Canboat.Entries;
            rows=entries.Where(r=>(filter.SelectedIndex==0 || r.Status==filter.Text) &&
                (source.SelectedIndex==0 || r.Source==source.Text) &&
                (term.Length==0 || r.Pgn.ToString().Contains(term) || ViewUi.Match(r.Description,term) ||
                 ViewUi.Match(r.Id,term) || ViewUi.Match(r.Discriminators,term) || ViewUi.Match(r.Fields,term) ||
                 r.Source=="Victron" && ViewUi.Match(r.Source,term) ||
                 r.Source=="Reference" && ViewUi.Match(r.Notes,term))).ToArray();
            grid.RowCount=rows.Length;
            string count=rows.Length==1?"1 result":$"{rows.Length} results";
            note.Text=source.Text=="Victron" || filter.Text=="Register" ?
                $"{count} · VE.Can registers v24 · {VictronRegisters.Entries.Count} register IDs · Receive only\r\n"+
                "PGN 61184 carries single frames and 126720 carries fast packets. The table shows the usual transport." :
                $"{count} · {Canboat.Entries.Count} entries · {Canboat.PgnCount} PGNs · {VictronRegisters.Entries.Count} Victron registers · Offline\r\n" +
                $"Community layouts are experimental. {Canboat.RawLayoutCount} PGNs are raw only. {Canboat.Custom?.Entries.Count ?? 0} custom definitions active.";
            InspectRow();
        }
        grid.CurrentCellChanged+=(_,_)=>InspectRow();
        search.TextChanged+=(_,_)=>RefreshResults();
        filter.SelectedIndexChanged+=(_,_)=>RefreshResults();
        source.SelectedIndexChanged+=(_,_)=>RefreshResults();
        dialog.Shown+=(_,_)=>{ search.Focus(); search.SelectAll(); InspectRow(); };
        RefreshResults();
        return dialog;
    }
}
