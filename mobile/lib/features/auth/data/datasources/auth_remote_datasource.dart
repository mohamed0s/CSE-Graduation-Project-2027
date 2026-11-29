import '../models/auth_response_model.dart';
import '../models/user_model.dart';

abstract class AuthRemoteDataSource {
  Future<AuthResponseModel> login({
    required String phoneNumber,
    required String password,
  });

  Future<AuthResponseModel> register({
    required String fullName,
    required String phoneNumber,
    required String email,
    required String password,
  });

  Future<UserModel> getCurrentUser();

  Future<void> logout(String refreshToken);
}
