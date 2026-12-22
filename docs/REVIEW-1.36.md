# Kiểm duyệt QiQi Photo Review 1.36.0

So với bản đánh giá ban đầu, các nhánh trước đã có TXT Filter dạng UserControl, lưới ảo hóa, cache ảnh, tiến độ theo byte, tạm dừng sao chép, Quick Preview và đổi ngôn ngữ trực tiếp. Không dùng lại điểm số cũ để kết luận về bản hiện tại. Lỗi bộ nhớ đáng chú ý là thumbnail sinh từ Loupe có thể nằm ngoài hàng đợi giới hạn của Grid. Bản 1.36 dùng chung một giới hạn cho cả hai đường nạp.

## Thứ tự duyệt

Các nhánh nối tiếp nhau, mỗi liên kết chỉ hiện phần thay đổi từ nhánh ngay trước. Bản mới nhất chứa tất cả các thay đổi. Không cần chuyển nhánh để chạy thử bản đóng gói.

| Nhánh | Phạm vi | Cách kiểm tra |
|---|---|---|
| [13](https://github.com/QiQi-IS-A-DEV/qiqi-photo-review/compare/phase-12-open-source-quality...phase-13-local-imaging) | Lưu mã 1.33 có sẵn trong máy: Excel, sao từ máy ảnh, preview nhúng RAW | So số lượng khớp giữa Excel và TXT; thử ảnh thật với và không có JPG đi kèm. |
| [14](https://github.com/QiQi-IS-A-DEV/qiqi-photo-review/compare/phase-13-local-imaging...phase-14-review-selection) | Lọc theo số, tên, định dạng, sắp xếp và ghép cặp | Ctrl+Shift+L, dán 12, 24, 30–35. So danh sách thiếu với ảnh đang hiện. Thử cùng số ở hai thư mục. Chấm sao một cặp, hoàn tác, chép và đếm hai file. |
| [15](https://github.com/QiQi-IS-A-DEV/qiqi-photo-review/compare/phase-14-review-selection...phase-15-compare-delivery) | So sánh và xuất JPEG | Ctrl chọn 2–4 ảnh, nhấn C, lăn và kéo chuột. Bấm tên ảnh để chọn, Esc để quay về. Ctrl+Shift+S xuất bản xem trước. Thử ảnh dọc, tên trùng, hủy giữa lô. |
| [16](https://github.com/QiQi-IS-A-DEV/qiqi-photo-review/compare/phase-15-compare-delivery...phase-16-lightweight) | Giới hạn 512 thumbnail và thêm lựa chọn Lite | So hai bản trên cùng máy, chuyển Grid/Loupe qua hơn 512 ảnh, quay lại đầu album và kiểm tra tải lại. Lite cần .NET 8 Desktop Runtime x64. |

## Giới hạn cần lưu ý khi duyệt

- Bản 1.36.0 qua 309 kiểm tra Release trên Windows bằng scripts/Verify.ps1, gồm các tình huống WPF và dữ liệu thử. Chưa đo độ trễ hoặc RAM cực đại với một bộ RAW thật trên ổ ngoài. Kích thước gói tải xuống không đo RAM khi chạy.
- Khi gộp, mỗi ô dùng đánh giá JPEG để hiển thị. Thao tác đánh giá và sao chép áp dụng cho cả cặp. Bỏ gộp nếu cần giữ đánh giá riêng. Chỉ ghép trường hợp một JPEG và một RAW cùng tên gốc trong cùng thư mục.
- So sánh dùng preview tối đa 2400 px. JPEG xuất từ dữ liệu xem trước, có thể nhỏ hơn cạnh dài yêu cầu và không kèm metadata. Không thay cho xuất ảnh từ phần mềm xử lý RAW.
- Các đề xuất còn lại để cân nhắc sau kiểm duyệt: khung định vị khi zoom trên Navigator, gán phím tùy ý, đồng bộ theme giữa hai không gian và tách tiếp ReviewWindow. Chưa có thay đổi tự động gộp nhánh.
