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
  $blue=New-AvenGradient '#27BDFF' '#0522AB';$red=New-AvenGradient '#FF5858' '#A3012A';$purple=New-AvenGradient '#E5B1FF' '#6600CA'
  $g.FillPath($blue,$p);$g.SetClip($p)
  $g.FillPolygon($red,[Drawing.Point[]]@('149,0','256,0','256,256','107,256'))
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
