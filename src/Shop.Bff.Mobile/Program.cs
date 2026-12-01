using Shop.Bff.Mobile;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

MobileBffApplication.Configure(builder);

WebApplication app = builder.Build();

MobileBffApplication.Map(app);

app.Run();
