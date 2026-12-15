using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;
using Wonju.CharacterShared;

namespace Wonju.PaintApp
{
    /// <summary>
    /// 내 PC 번호의 코인(예산)을 서버 GET /api/points/{id}에서 5초마다 받습니다 (지시서 026).
    /// 처음부터 못 받으면 기본 코인, 나중에 못 받으면 마지막 값을 그대로 씁니다.
    /// </summary>
    public class PointsClient
    {
        const float IntervalSeconds = 5f;

        [Serializable]
        class Response
        {
            public int total;
        }

        readonly AppConfig config;
        bool loaded;

        public PointsClient(AppConfig config) => this.config = config;

        public int Budget { get; private set; } = CharacterContract.BasePoints;

        /// <summary>예산이 바뀌면 호출됩니다. 인자 = 늘어난 양 (첫 성공은 0).</summary>
        public event Action<int> BudgetChanged;

        public IEnumerator Poll()
        {
            while (true)
            {
                if (config.HasValidStudentId)
                {
                    using var request = UnityWebRequest.Get($"{config.serverUrl}/api/points/{config.Id}");
                    request.timeout = 3;
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success)
                        Apply(JsonUtility.FromJson<Response>(request.downloadHandler.text).total);
                }
                yield return new WaitForSecondsRealtime(IntervalSeconds);
            }
        }

        void Apply(int budget)
        {
            int delta = loaded ? budget - Budget : 0;
            bool changed = !loaded || budget != Budget;
            loaded = true;
            Budget = budget;
            if (changed) BudgetChanged?.Invoke(delta);
        }
    }
}
