import 'package:mobile/core/api/api_consumer.dart';
import 'package:mobile/core/api/server_strings.dart';
import '../models/auth_response_model.dart';
import '../models/user_model.dart';
import 'auth_remote_datasource.dart';

class AuthRemoteDataSourceImpl implements AuthRemoteDataSource {
  final ApiConsumer apiConsumer;

  AuthRemoteDataSourceImpl({required this.apiConsumer});

  @override
  Future<AuthResponseModel> login({
    required String phoneNumber,
    required String password,
  }) async {
    final response = await apiConsumer.post(
      ServerStrings.login,
      body: {'email': phoneNumber, 'password': password},
    );
    return AuthResponseModel.fromJson(response as Map<String, dynamic>);
  }

  @override
  Future<AuthResponseModel> register({
    required String fullName,
    required String phoneNumber,
    required String email,
    required String password,
  }) async {
    final response = await apiConsumer.post(
      ServerStrings.register,
      body: {
        'fullName': fullName,
        'phoneNumber': phoneNumber,
        'email': email,
        'password': password,
      },
    );
    return AuthResponseModel.fromJson(response as Map<String, dynamic>);
  }

  @override
  Future<UserModel> getCurrentUser() async {
    final response = await apiConsumer.get(ServerStrings.me);
    return UserModel.fromJson(response as Map<String, dynamic>);
  }

  @override
  Future<void> logout(String refreshToken) async {
    await apiConsumer.post(
      ServerStrings.logout,
      body: {'refreshToken': refreshToken},
    );
  }
}
