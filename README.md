# the-shutdown-button

RDP 接続先の Windows PC で起動する、E Ink タブレット向けの電源操作アプリです。

## 起動

`artifacts\win-x64\the-shutdown-button.exe` を RDP 接続先の PC で開きます。実行には Windows x64 と [.NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) が必要です。

シャットダウンまたは再起動を押すと、同じウィンドウに確認が表示されます。「実行」でその PC に電源操作を要求します。キャンセルまたは Esc で元の画面に戻れます。電源操作には Windows アカウントのシャットダウン権限が必要です。

## PC ステータス

CPU と GPU の使用率、RAM と専用 VRAM、SSD・HDD の読み書き速度、固定ドライブの空き容量、ネットワーク送受信速度、稼働時間を表示します。GPU 使用率は最も負荷の高いエンジンの値です。グラフィックスドライバーや RDP セッションの条件で計測できない項目は「取得不可」と表示されます。

数値は起動直後の計測から10秒ごとに更新します。確認の表示中は画面上の数値を固定します。ウィンドウの初期サイズは 1152×648（16:9）で、RDP の作業領域が小さい場合は同比率で縮小します。

## ビルド

Windows 上の .NET 10 以降の SDK で実行します。

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:DebugType=None -o artifacts/win-x64
```
