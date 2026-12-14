using System;
using System.Drawing;
using System.Windows.Forms;
class Fixture : Form {
 protected override bool ShowWithoutActivation {get{return true;}}
 [STAThread] static void Main(){
  Application.EnableVisualStyles();
  var f=new Fixture{Text="QiMiniFixture",ClientSize=new Size(470,260),StartPosition=FormStartPosition.CenterScreen};
  var input=new TextBox{AccessibleName="Sample text",Name="sample",Location=new Point(25,30),Width=240};
  var button=new Button{Text="Count",Location=new Point(25,80),Size=new Size(180,50)};
  var toggle=new CheckBox{Text="Enabled",Location=new Point(25,154)};
  var label=new Label{Text="QI MINI DESKTOP",Font=new Font("Segoe UI",22),AutoSize=true,Location=new Point(24,195)};
  var delayed=new Button{Text="Delayed",Location=new Point(285,28),Size=new Size(135,36)};
  var duplicate=new Button{Text="Delayed",Location=new Point(285,83),Size=new Size(135,36)};
  var response=new Timer{Interval=35};
  delayed.Click+=(s,e)=>response.Start();
  response.Tick+=(s,e)=>{response.Stop();delayed.Text="Ready";duplicate.Enabled=false;};
  var count=0;
  button.Click+=(s,e)=>{button.Text="Count "+(++count);};
  f.Controls.AddRange(new Control[]{input,button,toggle,label,delayed,duplicate});
  var timer=new Timer{Interval=480000}; timer.Tick+=(s,e)=>f.Close();timer.Start();
  Application.Run(f);
 }
}
