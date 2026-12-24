# Sai Matchmaking Demo

[English](README.md) | Tiếng Việt

Dự án Unity mẫu, hướng dẫn cách thêm tính năng ghép trận online vào game bằng **Sai Server Unity SDK**. Demo có đủ các bước: đăng nhập, tìm hoặc tạo trận, chơi, rồi quay lại sảnh.

- **Chơi thử demo:** https://play.unity.com/en/games/a900c7b5-65b1-457f-97b1-de9e96186d2f/v100dev
- **Tải SDK:** https://github.com/SaiGame-studio/ss-unity/releases
- **Hướng dẫn Matchmaking:** https://server.saigame.studio/tutorials/guides/matchmaking-modes

## Demo có gì

| Scene&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; | Chức năng |
|---|---|
| `0-login` | Đăng ký hoặc đăng nhập bằng mật khẩu (có hỗ trợ 2FA) hoặc Google |
| `1-lobby` | Chọn chế độ, chơi nhanh, lập nhóm, tạo phòng, mời người chơi, thêm bot, chạy các bài test ghép trận |
| `3-match` | Trận đấu nhỏ, người sống sót cuối cùng sẽ thắng: bấm vào một người chơi để bắn họ. Mọi client đều phát lại cùng một nhật ký hành động từ server |

Bot là các tài khoản thật được đăng nhập trên cùng một client, nên bạn có thể tự test các tình huống nhiều người chơi một mình.

## Chạy trong Unity

1. Clone repo này và mở bằng **Unity 6000.7.0f1**. SDK đã có sẵn trong `Assets/SaiGame`.
2. Mở `Assets/_demo/Scenes/0-login.unity` và bấm **Play**.
3. Đăng ký hoặc đăng nhập, rồi bắt đầu trận từ sảnh.

Demo kết nối tới Sai Server bản production nên cần có mạng internet.

## Dùng cho game của bạn

1. Tải SDK từ [trang releases](https://github.com/SaiGame-studio/ss-unity/releases) và import vào dự án.
2. Thêm prefab `SaiServer` vào scene và điền Game ID của bạn.
3. Tham khảo các script trong `Assets/_demo/Scripts`.

Xem thêm [README của SDK](Assets/SaiGame/README.md).

## Video

[![Xem video trên YouTube](https://img.youtube.com/vi/TMaGpJL7-bs/maxresdefault.jpg)](https://www.youtube.com/watch?v=TMaGpJL7-bs)

▶ Bấm vào ảnh để xem trên YouTube.
