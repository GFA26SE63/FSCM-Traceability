# FSCM Traceability — ứng dụng nhà máy deploy riêng

Project tự build/publish, không có ProjectReference hoặc source-link đến FSCM. Giao diện và API nhà máy được phục vụ cùng một domain/process. Chỉ kết nối DB `fscm_traceability`; không có connection string DB kho. Hai ứng dụng tích hợp bằng HTTP.

## Ghi nhận sản lượng theo lịch ngày

Trang chủ mở **Lịch sản xuất** khi trực tuyến. Chọn **Ngày**, tìm SKU và bấm **Ghi nhận lô**. Ngày sản xuất mặc định là ngày thực tế tại Việt Nam. Nếu sản xuất sớm hoặc trễ, lô vẫn liên kết với ngày kế hoạch đã chọn. Màn **Lô đã sản xuất** (`/production`) hiển thị 100 lô gần nhất, chi tiết mã, in QR và **Tạo lô thủ công**. Luồng thủ công vẫn dùng được với danh mục ngoại tuyến.

- Lịch 120 thùng đã làm 100, nhập 25 sẽ cấp mã cho **một lô** gồm 20 thùng theo lịch và 5 thùng bổ sung. Đánh dấu **Toàn bộ lô này là hàng bổ sung** để giữ nguyên phần còn thiếu. Khi đã đủ lịch, chọn **Sản xuất bổ sung**.
- Chọn lý do bù hàng thiếu, hỏng hoặc sản xuất dự phòng. Có thể kèm mã kho hoặc số biên bản. Đây là thông tin tra cứu. Phiếu xuất bù vẫn cần biên bản nhận đủ điều kiện từ FSCM và chỉ được xuất trong phạm vi còn thiếu. Hư hỏng phát sinh sau nhập kho cần được xử lý theo nghiệp vụ kho.
- Phiếu xuất bù ưu tiên thùng bổ sung trong lô đã chọn. Phiếu thường ưu tiên thùng theo lịch. Chi tiết lô đánh dấu từng CID bổ sung. Việc cấp mã không tự điều chỉnh lịch, số nhận kho hay nguồn cung cam kết.
- Mỗi lần tạo lô vẫn giới hạn 9.999 thùng và 50.000 sản phẩm. Nếu vượt khả năng cấp mã của một lô, chia thành nhiều lô.
- Trước khi chạy bản này, áp dụng migration `20261217021241_TrackSupplementalCartons` theo hướng dẫn migration bên dưới. Các lô và mã cũ được giữ nguyên, mặc định có 0 thùng bổ sung.

## Đồng bộ lịch sản xuất và nguồn cung

Khi xem lịch hoặc đối soát nguồn cung, nhà máy gửi phiên bản đã biết tới `POST /api/v1/factory-traceability/production-schedules/changes`. FSCM trả 204 nếu lịch vẫn giữ nguyên. Khi có thay đổi, FSCM gửi các tháng cần thay thế và danh sách tháng đã thu hồi. Tháng có sản lượng bằng 0 vẫn có hiệu lực và được ưu tiên hơn kế hoạch năm.

FSCM gọi `POST /api/integration/production-supply/changes` để lấy các nhóm tuần có thay đổi, bao gồm cả hàng đã nhận, nhận bổ sung và phân bổ đã hủy. Hai API dùng khóa tích hợp hiện có. Các đường GET cũ vẫn hoạt động khi triển khai lần lượt hai dịch vụ.

Trên Azure App Service, nhà máy lưu bản đã xác minh dưới dạng mã hóa trong `HOME/data/fscm-sync`. Khi ứng dụng khởi động lại, nhà máy xác minh lại phiên bản với FSCM trước khi sử dụng. Nếu chưa có bản lưu hợp lệ thì cần tải dữ liệu ban đầu.

## Chạy local

```powershell
dotnet run --project "C:\Users\Thien\Downloads\CapstoneProject\PackageCode\FSCM-Traceability" --launch-profile http
```

Mở http://localhost:5250/ và đăng nhập bằng Admin FSCM. Backend FSCM local phải chạy ở http://localhost:5246/ để đăng nhập và lấy SKU/kho. Sau khi đã có dữ liệu sản xuất, các endpoint tích hợp manifest/ACK chỉ cần DB nhà máy và khóa dịch vụ, không gọi ngược FSCM.

`appsettings.Local.json` là cấu hình cục bộ đã git-ignore; không publish file đó. Chỉnh URL/kết nối bằng biến môi trường khi deploy.

## Cấu hình deploy

| Ứng dụng | Biến môi trường | Giá trị |
|---|---|---|
| Traceability | `ConnectionStrings__TraceabilityConnection` | Kết nối DB `fscm_traceability` |
| Traceability | `Fscm__BaseUrl` | Origin API FSCM, có dấu `/` cuối, dùng HTTPS khi deploy |
| Traceability | `Integration__ApiKey` | Khóa dịch vụ ngẫu nhiên, tối thiểu 32 ký tự |
| Traceability | `CatalogSync__IntervalMinutes` | Khoảng lặp khởi tạo khi chưa có cài đặt, mặc định 5 phút |
| Traceability | `CatalogSync__OfflineMaxAgeHours` | Bản SKU dùng offline tối đa 8 giờ theo mặc định |
| Traceability | `DataProtection__KeyPath` | Thư mục persistent cho khóa cookie; App Service Windows dùng `D:\home\site\keys`, Docker dùng `/keys` |
| FSCM | `Traceability__BaseUrl` | Origin API traceability, có dấu `/` cuối |
| FSCM | `Traceability__PublicUrl` | URL giao diện traceability để mở từ FSCM |
| FSCM | `Traceability__ApiKey` | Cùng khóa dịch vụ phía traceability |

Không cấu hình DB kho hoặc JWT signing secret trong traceability. Đăng nhập/kiểm tra tài khoản qua API FSCM; token được giữ trong cookie mã hóa HttpOnly của nhà máy, không trả token cho JavaScript hoặc lưu localStorage. API đăng nhập giới hạn tần suất; thao tác giao diện yêu cầu custom header để chặn form cross-site. Endpoint dịch vụ dùng khóa riêng và so sánh constant time. Chỉ expose HTTPS khi deploy để cookie Secure hoạt động.

### Số lượng lô sản xuất và quy chuẩn đóng gói

Mỗi lần bấm **Sản xuất & cấp mã** tạo một lô truy xuất với đúng số thùng đã nhập. Ví dụ 25 thùng, 12 sản phẩm/thùng tạo một mã lô, 25 mã carton và 300 serial sản phẩm. Không chia số thùng thành nhiều lô, không yêu cầu bội số của một kích thước lô.

Master Data chỉ cấu hình `productId` và `unitsPerCarton`. API tạo lô nhận `factoryCode`, `productionLine`, `productId`, `productionDate`, `expirationDate`, `cartonCount`; không còn nhận số lô hoặc quy chuẩn thùng/lô. Giới hạn mỗi lần tạo vẫn là 9.999 thùng và 50.000 sản phẩm.

### Xem lịch sản xuất từ FSCM

Trong **Sản xuất → Lịch sản xuất**, chọn ngày, tuần (thứ Hai đến Chủ nhật), tháng hoặc năm để xem số thùng đã duyệt. Chọn một ngày trên lịch để xem từng SKU, kho nhận và ngày dự kiến xuất hàng, sẵn sàng tại kho. Nút **Theo SKU và kho** hiển thị kế hoạch và thực tế của cả kỳ. SKU thiếu quy chuẩn đóng gói vẫn xuất hiện trên lịch và cần được cấu hình trong Master Data trước khi tạo lô.

Triển khai API FSCM trước, sau đó chạy migration `20261214063732_LinkFscmMasterPlans` của nhà máy. Giao diện và API nhà máy chỉ cho xem lịch. Mọi thao tác lập lịch, điều chỉnh và phê duyệt thực hiện trong FSCM.

### Đồng bộ danh mục SKU và sản xuất khi mất kết nối

Traceability lấy toàn bộ SKU đang phát hành từ FSCM qua `GET /api/v1/factory-traceability/sku-master` bằng khóa dịch vụ. Trong **Cấu hình Master Data → Lịch đồng bộ SKU**, Admin chọn lặp lại theo phút hoặc chạy vào các giờ cố định hằng ngày theo giờ Việt Nam. Cài đặt được lưu trong DB Traceability. Worker kiểm tra lịch mỗi 15 giây. Khoảng lặp ban đầu mặc định là 5 phút. Mỗi lần đồng bộ thành công thay thế toàn bộ bản danh mục trong DB Traceability. Nếu lần đồng bộ lỗi, hệ thống giữ bản thành công gần nhất và thử lại vào kỳ sau.

Khi FSCM gián đoạn, Admin đã đăng nhập và còn phiên hợp lệ có thể tạo BID, tính HSD từ `ShelfLifeHours` của bản danh mục đồng bộ trong 8 giờ gần nhất và in tem từ Traceability. BID lưu HSD đã xác nhận, thời hạn chuẩn đã dùng, thời điểm cập nhật SKU và thời điểm đồng bộ nếu tạo offline. Cần kết nối FSCM để đăng nhập mới. Cả hai luồng phát hành pallet vẫn kiểm tra trực tiếp kho nhận và tình trạng thu hồi trước khi xuất.

### Docker / hosting container khác (tùy chọn)

**Build context chính là thư mục này**, không cần build backend FSCM:

```powershell
docker build -t fscm-traceability .
```

Cấp các biến môi trường ở bảng trên, mount persistent volume `/keys`, expose cổng container `8080`, đặt health probe `/health` và readiness `/health/ready`. Có thể deploy image này thành Azure Container App / Web App for Containers riêng, hoặc hosting container tương đương; domain và lịch deploy độc lập FSCM.

Compose mẫu nhận env qua file cục bộ `factory.local.env` (không commit). Nếu chạy Production cần reverse proxy HTTPS trước cổng 5250; để thử HTTP local đặt `ASPNETCORE_ENVIRONMENT=Development`.

```powershell
docker compose --env-file factory.local.env up -d --build
```

For Azure App Service Windows code deployment, see
[`docs/deployment/azure-app-service.md`](docs/deployment/azure-app-service.md).

### Migration và dữ liệu đã có

Project giữ nguyên ID migration `InitialFactoryDatabase` đã áp dụng và giữ nguyên tên bảng/ID/BID/PID/CID/UID. Không tạo database thay thế hoặc reset dữ liệu.

```powershell
dotnet run --project . -- --migrate
```

Hoặc với container đã có env/volume:

```powershell
docker compose --env-file factory.local.env run --rm traceability --migrate
```

Chạy migration một lần trước khi bật replica mới. Với schema hiện tại, migration nhận biết lịch sử đã áp dụng và không tạo lại bảng.

## API

- Giao diện quản trị: `/api/session/login`, `/api/session`, `/api/catalog/products`, `/api/catalog/warehouses`, `/api/transport`, `/api/batches`, `/api/batches/simulate`, `/api/batches/{id}/dispatch`, `/api/pallets/{code}/manifest`, in nhãn theo pallet/carton, `/api/trace`.

### Danh mục vận chuyển nhà máy

Admin khai báo xe và tài xế tại **Master Data → Danh mục xe & tài xế** trước khi xuất hàng. Có thể sửa thông tin hoặc chuyển sang **Ngừng sử dụng**; chỉ bản ghi đang hoạt động được chọn cho phiếu mới. Danh mục này thuộc nhà máy, tách khỏi đội xe do các kho FSCM quản lý.

Các yêu cầu `POST /api/dispatches` (gồm xuất bù) và `POST /api/batches/{id}/dispatch` nhận `vehicleId` và `driverId` từ `GET /api/transport`, thay cho chuỗi nhập tay `vehicleNumber`/`driverName`. Phiếu đã phát hành lưu biển số và tên tài xế tại thời điểm xuất; thay đổi danh mục không đổi lịch sử. Phiếu cũ vẫn đọc/in được sau migration và không cần gán lại danh mục.
- FSCM → traceability: `GET /api/integration/pallets/{code}/manifest`, `GET /api/integration/trace?code=...`, `POST /api/integration/receipts`; mọi request cần `X-Traceability-Key`.
- Traceability → FSCM: đăng nhập/refresh/me và đọc catalog products/warehouses bằng token của người dùng. Không có browser CORS trực tiếp giữa hai app.
- FSCM ghi snapshot manifest/tồn/phiếu/outbox trong một giao dịch ở DB kho. Worker gửi ACK qua HTTP và retry; replay không cộng tồn và không nhận lại pallet.

Project hiện vẫn lưu trong cùng repository để review và giữ lịch sử thay đổi; thư mục này có thể đưa sang repository khác nguyên vẹn vì không phụ thuộc source ngoài thư mục. Chưa tạo tài nguyên hosting hoặc deploy image lên server.

## Quy định UI: chi tiết mở bằng popup

Màn có danh sách (lô, pallet, carton, kết quả tra cứu…) mà mỗi mục có thể xem chi tiết thì mỗi mục phải có nút **"Xem chi tiết"**; bấm vào mở popup (`<dialog>` với `showModal()`, như `batch-dialog`). **Không** hiển thị chi tiết thành khối mới ở cuối trang hay chèn bên dưới danh sách. Popup có nút "Đóng" và đóng được bằng phím Esc. Khi thêm màn mới, theo đúng mẫu `openBatch` trong `wwwroot/app.js`.

## In mã QR cho lô sản xuất

Khi tạo lô (`POST /api/batches/simulate`), hệ thống cấp sẵn toàn bộ mã BID / PID / CID / UID trong cùng giao dịch; không có bước sinh mã riêng. Nhãn QR in từ chính các mã đã cấp, không cấp lại mã:

| Nhãn | Endpoint (chỉ giao diện Admin) | Nút trên giao diện |
|---|---|---|
| Cả lô: QR batch + QR từng pallet | `GET /api/batches/{id}/labels` | "In QR lô" ở danh sách lô; "In QR lô (batch + pallet)" trong popup chi tiết |
| Cả lô, kèm QR từng carton | `GET /api/batches/{id}/labels?cartons=true` | "In QR đầy đủ (kèm carton)" trong popup chi tiết |
| Một pallet: QR batch + pallet + carton của pallet | `GET /api/pallets/{code}/labels` | "In QR" ở bảng pallet |
| Serial sản phẩm của một carton | `GET /api/cartons/{code}/unit-labels` | "In QR sản phẩm" ở bảng carton |

Các endpoint in nhãn chỉ đọc DB nhà máy, không đổi schema và không thuộc API tích hợp `/api/integration/*` với FSCM.

## Xem lại lô và mapping

Nút Xem chi tiết mở dialog riêng, tải metadata trực tiếp từ database theo ID (không dựa vào danh sách 100 lô gần nhất). Dialog có bảng pallet và tổng carton/sản phẩm, tab Carton và Serial sản phẩm. Chọn Xem carton ở pallet, Xem serial ở carton, hoặc tìm PID/CID/UID/SKU; bảng phân trang 50 dòng và giữ đúng chuỗi batch–pallet–carton. URL hash lưu lô và bộ lọc để tải lại trang vẫn xem đúng dữ liệu. Tra cứu BID cũ rồi chọn Mở chi tiết lô và mapping cũng mở được lô ngoài danh sách gần đây.

API đọc mới: `GET /api/batches/{id}` và `GET /api/batches/{id}/mapping?level=cartons|units&pallet=...&carton=...&search=...&page=1&pageSize=50`. Không thay schema, không sinh lại mã. Sau cập nhật phải restart API rồi Ctrl+F5 để nạp JS mới. Script `scripts/Restart-Traceability.ps1` ở repo FSCM chỉ dừng đúng instance traceability ở cổng 5250 sau khi xác minh executable thuộc project; không dừng các process .NET khác.

Chạy regression giao diện (Node có sẵn, không cần npm install): `node --test tests/batch-details.test.cjs`.

## Source layout and deployment entry point

The active production simulator, receipt inspection protocol, database migrations and web UI are in the root project `FSCM.Traceability.csproj`. Publish this project to deploy it as App Service code; Docker remains an optional hosting path. This app serves its UI and API together, uses the separate traceability database, and integrates with FSCM over HTTP.

The repository contains only the active root application; deployment builds from this directory.

## Published production schedules

Traceability reads `GET /api/v1/factory-traceability/production-schedules/active` using the shared service key. Viewing schedules, looking up released plans, creating a batch online or checking delivery supply refreshes the projection in the factory database. The public factory schedule routes only accept GET. During offline production the latest local release remains available for automatic batch linkage.

The response contains `months` (first day of each covered month) and `lines` (positive scheduled quantities). Each line carries `scheduleId` for its day/SKU, `distributionId` for the warehouse allocation, `plannedDispatchDate` and `readyAtWarehouseDate`. Each ID is stable across revisions. The factory requests the feed using `X-Traceability-Key` with the existing shared integration key.

The feed lists every covered month, including months with no demand, and positive daily quantities by SKU and warehouse. A revised release reuses the matching day/SKU ID to preserve existing batch links. Disappearing releases or warehouse allocations retain cancelled records with zero available quantity. A legacy weekly, monthly or annual release overlapping a covered month is retired as a whole to prevent duplicate supply. Unrelated legacy commitments remain available for reconciliation.

The integration-authenticated `GET /api/integration/production-supply?from=2026-12-12` returns `{id,productId,destinationWarehouseId,quantity,readyAtWarehouseDate,planId,version,status,plannedQuantity,receivedQuantity}`. `id` is the stable distribution identity, `version` is the released revision, and `quantity` is distributed cartons minus physically received cartons, clamped at zero. The feed deliberately retains past, zero and Cancelled rows regardless of `from` so consumers can reconcile safely. Accepted and physically quarantined cartons count as received; missing cartons count only after a receipt supplement acknowledges their physical arrival. Production alone does not reduce the forecast. Receipts for the same warehouse are apportioned to active distributions by ready date and ID, then cancellation metadata, without subtracting a receipt twice.

Batch simulation accepts an optional `productionScheduleId` for early or delayed execution. Otherwise the unique released day/SKU schedule is linked automatically. Ad-hoc production remains valid when none exists. The optional `includeCompleted=true` parameter on `GET /api/production-schedules/available?productId={id}` includes completed plans. The daily calendar supplies the local schedule ID and published version. Revisions preserve existing cartons and receipt evidence.

For a linked lot the form sends `expectedPublishedVersion` and `supplementalCartonCount`, including zero. Only the planned portion counts toward the released total. The extra portion must be the exact overflow or the entire lot and requires `supplementReason` (`replacement` or `reserve`). Optional `supplementReference` accepts up to 120 characters. Reload the schedule if the version or split conflicts. The schedule exposes `producedQuantity` for planned cartons and `supplementalQuantity` for additional cartons. Sum both for actual output. `remainingQuantity` sums positive shortfalls per release so that surplus on one day cannot cover another day.

Migration `VersionProductionDistributionPlans` preserves a legacy one-warehouse source ID equal to its schedule ID. Existing destination schedules become Published and no-destination schedules become Draft. It adds lineage for historic batches matching the unique published day/SKU schedule while preserving their issued identities and receipt records.

Validation: `node --test tests/*.test.cjs`; set `FSCM_FACTORY_TEST_POSTGRES` to a disposable local PostgreSQL cluster and run `dotnet test tests/FSCM.Traceability.Tests.csproj`. Integration tests create/drop unique databases and exercise multiple warehouses, revisions, cancellation, partial/quarantined/missing and supplemental receipts, receipt apportioning, released-capacity limits, concurrent synchronization and legacy migration.
