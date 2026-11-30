# Wiaoj.Security.Testing

Test helpers for applications that consume Wiaoj.Security. Register
AddFakeSecretProtector<TContext>() when the test should replace the protector.
Use AddFakeSecurityInfrastructure() to keep the real protector and key ring but
replace master-key and persistent key storage with test equivalents. Neither
configuration should be used in production.
