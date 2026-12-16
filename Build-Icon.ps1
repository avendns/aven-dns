Add-Type -AssemblyName System.Drawing
$frames = foreach($n in 256,128,64,48,32,24,16){
  $b=[Drawing.Bitmap]::new($n,$n)
  $g=[Drawing.Graphics]::FromImage($b)
  $g.SmoothingMode='AntiAlias'
  $g.ScaleTransform($n/256,$n/256)
  $p=[Drawing.Drawing2D.GraphicsPath]::new()
  $p.AddArc(4,4,110,110,180,90);$p.AddArc(142,4,110,110,270,90);$p.AddArc(142,142,110,110,0,90);$p.AddArc(4,142,110,110,90,90);$p.CloseFigure()
  function New-AvenGradient($a,$c){
    [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,256,256),[Drawing.ColorTranslator]::FromHtml($a),[Drawing.ColorTranslator]::FromHtml($c),78.0)
  }
  $blue=New-AvenGradient '#159DFF' '#0027BD';$red=New-AvenGradient '#FF4038' '#C0000D';$purple=New-AvenGradient '#CC86FF' '#7300DE'
  $g.FillPath($blue,$p);$g.SetClip($p)
  $g.FillPolygon($red,[Drawing.Point[]]@('128,0','256,0','256,256','128,256'))
  $g.ResetClip()
  $a=[Drawing.Point[]]@('128,36','222,209','176,209','157,172','99,172','82,209','34,209')
  $letter=[Drawing.Drawing2D.GraphicsPath]::new()
  $letter.AddPolygon($a);$letter.AddPolygon([Drawing.Point[]]@('128,104','111,143','145,143'))
  $edge=[Drawing.Pen]::new([Drawing.Color]::FromArgb(225,27,6,79),13);$edge.LineJoin='Round'
  $g.DrawPath($edge,$letter);$g.FillPath($purple,$letter)
  $mem=[IO.MemoryStream]::new();$b.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
  [pscustomobject]@{N=$n;Data=$mem.ToArray()}
  foreach($obj in $mem,$letter,$p,$edge,$blue,$red,$purple,$g,$b){$obj.Dispose()}
}
$w=[IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot\Split.ico"))
try{
  $w.Write([int16]0);$w.Write([int16]1);$w.Write([int16]$frames.Count);$offset=6+16*$frames.Count
  foreach($f in $frames){$w.Write([byte]($f.N%256));$w.Write([byte]($f.N%256));$w.Write([int16]0);$w.Write([int16]1);$w.Write([int16]32);$w.Write([int]$f.Data.Length);$w.Write([int]$offset);$offset+=$f.Data.Length}
  foreach($f in $frames){$w.Write([byte[]]$f.Data)}
}finally{$w.Dispose()}
$icon=[Drawing.Icon]::new("$PSScriptRoot\Split.ico",256,256)
$icon.ToBitmap().Save("$PSScriptRoot\SplitMark.png",[Drawing.Imaging.ImageFormat]::Png)
$wizard=[Drawing.Bitmap]::new(492,942);$canvas=[Drawing.Graphics]::FromImage($wizard)
$canvas.SmoothingMode='AntiAlias';$canvas.Clear([Drawing.ColorTranslator]::FromHtml('#050917'))
foreach($x in 0,492){
  $pen=[Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($(if($x){'#E82441'}else{'#087BFA'})),2)
  foreach($n in 0..28){$canvas.DrawBezier($pen,$x,110+$n*4,492-$x,200+$n*7,$x,680+$n*8,492-$x,790+$n*6)}
  $pen.Dispose()
}
$canvas.FillRectangle([Drawing.Brushes]::Black,0,290,492,360)
$canvas.DrawIcon($icon,118,310)
$canvas.DrawString('A V E N',[Drawing.Font]::new('Segoe UI',37,[Drawing.FontStyle]::Bold),[Drawing.Brushes]::White,144,565)
$wizard.Save("$PSScriptRoot\SplitWizard.png",[Drawing.Imaging.ImageFormat]::Png)
$canvas.Dispose();$wizard.Dispose();$icon.Dispose()
